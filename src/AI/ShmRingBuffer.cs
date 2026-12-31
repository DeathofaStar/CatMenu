using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using CatMenu.Core;

namespace CatMenu.AI
{
    public enum ShmOpcode : uint
    {
        Nop = 0,
        Step = 1,
        Reset = 2,
        SaveFork = 3,
        LoadFork = 4,
        Close = 5
    }

    public struct ShmCandidateMove
    {
        public int Verb;
        public int Source;
        public int Target;
        public float Prior;
        public float QValue;
        public float Visits;
    }

    public sealed class ShmPlannerResponse
    {
        public FactoredAction ChosenAction;
        public float RootPWinFight;
        public float RootPWinRun;
        public float RootCvarKeepHp;
        public float RootPredClearSec;
        public ShmCandidateMove[] TopCandidates = new ShmCandidateMove[5];
        public string RationaleHeadline = "";
        public ShmOpcode Command = ShmOpcode.Step;
        public int ForkSlotId;
    }

    /// <summary>
    /// Zero-copy cache-line-aligned /dev/shm binary ring buffer ("CMRL" v1, 68,416 bytes)
    /// resolving Linux /dev/shm/catmenu_rl_&lt;worker&gt;, Proton Z:\dev\shm\catmenu_rl_&lt;worker&gt;,
    /// and automatic 127.0.0.1 TCP loopback fallback when shared memory is unavailable.
    /// Hard-asserts save_realm_assert == 1 (SaveRealm.AiIsolated) on every frame.
    /// </summary>
    public sealed class ShmRingBuffer : IDisposable
    {
        public const uint MagicCmrl = 0x434D524C; // "CMRL"
        public const uint ProtocolVersion = 1;

        public const int HeaderBytes = 64;
        public const int ObsOffset = 64;
        public const int YardOffset = 64;                          // 2016 * 4 = 8064
        public const int LanesOffset = 8128;                       // 1536 * 4 = 6144
        public const int EntitiesOffset = 14272;                   // 3840 * 4 = 15360
        public const int EntityIrOffset = 29632;                   // 6144 * 4 = 24576
        public const int EdgesOffset = 54208;                      // 768  * 4 = 3072
        public const int PilesOffset = 57280;                      // 128  * 4 = 512
        public const int GlobalOffset = 57792;                     // 48   * 4 = 192 -> ends at 57984

        public const int MaskOffset = 57984;
        public const int VerbMaskOffset = 57984;                   // 16
        public const int SrcMaskOffset = 58000;                    // 1536
        public const int TgtMaskOffset = 59536;                    // 1408
        public const int SrcYardMaskOffset = 60944;                // 6912 -> ends at 67856 (+48 pad -> 67904)

        public const int ResponseOffset = 67904;                   // 512 bytes -> ends at 68416
        public const int TotalBufferBytes = 68416;

        private FileStream _backingStream;
        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private ulong _localObsSeq;
        private ulong _lastSeenActSeq;

        public string ResolvedPath { get; private set; } = "";
        public bool IsOpen => _view != null;
        public ulong CurrentObsSeq => _localObsSeq;

        public static string ResolveShmFilePath(string prefix, string workerId)
        {
            string safeId = string.IsNullOrWhiteSpace(workerId) ? "0" : workerId.Trim();
            string linuxPath = $"/dev/shm/{prefix}_{safeId}";
            if (Directory.Exists("/dev/shm"))
                return linuxPath;

            const string protonDir = @"Z:\dev\shm";
            if (Directory.Exists(protonDir))
                return Path.Combine(protonDir, $"{prefix}_{safeId}");

            string fallbackDir = Path.Combine(AiVaultStore.VaultRoot, "ipc");
            Directory.CreateDirectory(fallbackDir);
            return Path.Combine(fallbackDir, $"{prefix}_{safeId}");
        }

        public bool Open(string workerId)
        {
            Close();
            try
            {
                ResolvedPath = ResolveShmFilePath("catmenu_rl", workerId);
                string dir = Path.GetDirectoryName(ResolvedPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                _backingStream = new FileStream(
                    ResolvedPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite);

                if (_backingStream.Length < TotalBufferBytes)
                    _backingStream.SetLength(TotalBufferBytes);

                _mmf = MemoryMappedFile.CreateFromFile(
                    _backingStream,
                    mapName: null,
                    capacity: TotalBufferBytes,
                    MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,
                    leaveOpen: false);

                _view = _mmf.CreateViewAccessor(0, TotalBufferBytes, MemoryMappedFileAccess.ReadWrite);

                uint existingMagic = _view.ReadUInt32(0);
                if (existingMagic != MagicCmrl)
                {
                    _view.Write(0, MagicCmrl);
                    _view.Write(4, ProtocolVersion);
                    _view.Write(8, 0UL);
                    _view.Write(16, 0UL);
                    _view.Write(28, 1U); // save_realm_assert = 1 (AiIsolated)
                    _view.Flush();
                }

                _localObsSeq = _view.ReadUInt64(8);
                _lastSeenActSeq = _view.ReadUInt64(16);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.LogWarn("ShmRingBuffer.Open", ex);
                Close();
                return false;
            }
        }

        public void PublishObservation(
            FullGameObservation obs,
            FactoredLegalMasks masks,
            float stepReward,
            bool inFight,
            bool done,
            int seed,
            int trialLevel)
        {
            if (_view == null) throw new InvalidOperationException("ShmRingBuffer is not open.");
            if (!SaveRealmManager.IsAiIsolated)
                throw new InvalidOperationException("SaveRealm Firewall: Refusing /dev/shm RL publish outside SaveRealm.AiIsolated!");

            uint flags = (AiVaultStore.IsHeadlessWorker ? 1u : 0u)
                         | (inFight ? 2u : 0u)
                         | (done ? 4u : 0u);

            _view.WriteArray(YardOffset, obs.Yard, 0, obs.Yard.Length);
            _view.WriteArray(LanesOffset, obs.Lanes, 0, obs.Lanes.Length);
            _view.WriteArray(EntitiesOffset, obs.Entities, 0, obs.Entities.Length);
            _view.WriteArray(EntityIrOffset, obs.EntityIr, 0, obs.EntityIr.Length);
            _view.WriteArray(EdgesOffset, obs.Edges, 0, obs.Edges.Length);
            _view.WriteArray(PilesOffset, obs.Piles, 0, obs.Piles.Length);
            _view.WriteArray(GlobalOffset, obs.Global, 0, obs.Global.Length);

            _view.WriteArray(VerbMaskOffset, masks.VerbMask, 0, masks.VerbMask.Length);
            _view.WriteArray(SrcMaskOffset, masks.SrcMask, 0, masks.SrcMask.Length);
            _view.WriteArray(TgtMaskOffset, masks.TgtMask, 0, masks.TgtMask.Length);
            _view.WriteArray(SrcYardMaskOffset, masks.SrcYardMask, 0, masks.SrcYardMask.Length);

            _view.Write(0, MagicCmrl);
            _view.Write(4, ProtocolVersion);
            _view.Write(24, flags);
            _view.Write(28, 1U); // Hard SaveRealm.AiIsolated assert == 1
            _view.Write(36, stepReward);
            _view.Write(44, seed);
            _view.Write(48, trialLevel);

            Thread.MemoryBarrier();
            _localObsSeq++;
            _view.Write(8, _localObsSeq);
        }

        public bool TryPollActionResponse(int timeoutMs, out ShmPlannerResponse response, bool requireCurrentObsSeq = false)
        {
            response = null;
            if (_view == null) return false;

            long deadlineTicks = DateTime.UtcNow.Ticks + TimeSpan.FromMilliseconds(Math.Max(0, timeoutMs)).Ticks;
            while (true)
            {
                ulong actSeq = _view.ReadUInt64(16);
                if (actSeq > _lastSeenActSeq)
                {
                    if (requireCurrentObsSeq && actSeq < _localObsSeq)
                    {
                        // Discard stale late response belonging to an earlier timed-out or terminal frame
                        _lastSeenActSeq = actSeq;
                    }
                    else
                    {
                        Thread.MemoryBarrier();
                        uint realmAssert = _view.ReadUInt32(28);
                        if (realmAssert != 1U)
                            throw new InvalidOperationException("Corrupted save_realm_assert in /dev/shm response!");

                        _lastSeenActSeq = actSeq;
                        var cmd = (ShmOpcode)_view.ReadUInt32(32);
                        int forkId = _view.ReadInt32(40);

                        int verb = _view.ReadInt32(ResponseOffset + 0);
                        int src = _view.ReadInt32(ResponseOffset + 4);
                        int tgt = _view.ReadInt32(ResponseOffset + 8);

                        var resp = new ShmPlannerResponse
                        {
                            Command = cmd,
                            ForkSlotId = forkId,
                            ChosenAction = new FactoredAction((AiVerb)Math.Clamp(verb, 0, 15), src, tgt),
                            RootPWinFight = _view.ReadSingle(ResponseOffset + 12),
                            RootPWinRun = _view.ReadSingle(ResponseOffset + 16),
                            RootCvarKeepHp = _view.ReadSingle(ResponseOffset + 20),
                            RootPredClearSec = _view.ReadSingle(ResponseOffset + 24)
                        };

                        int candOffset = ResponseOffset + 28;
                        for (int i = 0; i < 5; i++)
                        {
                            int cBase = candOffset + i * 24;
                            resp.TopCandidates[i] = new ShmCandidateMove
                            {
                                Verb = _view.ReadInt32(cBase + 0),
                                Source = _view.ReadInt32(cBase + 4),
                                Target = _view.ReadInt32(cBase + 8),
                                Prior = _view.ReadSingle(cBase + 12),
                                QValue = _view.ReadSingle(cBase + 16),
                                Visits = _view.ReadSingle(cBase + 20)
                            };
                        }

                        byte[] txtBuf = new byte[364];
                        _view.ReadArray(ResponseOffset + 148, txtBuf, 0, txtBuf.Length);
                        int nulIdx = Array.IndexOf(txtBuf, (byte)0);
                        int len = nulIdx >= 0 ? nulIdx : txtBuf.Length;
                        resp.RationaleHeadline = len > 0 ? Encoding.UTF8.GetString(txtBuf, 0, len) : "";
                        response = resp;
                        return true;
                    }
                }

                if (DateTime.UtcNow.Ticks >= deadlineTicks)
                    return false;
                Thread.SpinWait(64);
            }
        }

        /// <summary>
        /// Automatic localhost 127.0.0.1 TCP fallback frame exchange if Proton container lacks Z:\dev\shm.
        /// </summary>
        public static bool TryTcpFallbackExchange(int port, byte[] fullBuffer, int timeoutMs = 50)
        {
            try
            {
                using var client = new TcpClient();
                var ar = client.BeginConnect("127.0.0.1", port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                client.EndConnect(ar);
                using var ns = client.GetStream();
                ns.ReadTimeout = timeoutMs;
                ns.WriteTimeout = timeoutMs;
                ns.Write(fullBuffer, 0, ResponseOffset);
                int read = 0;
                while (read < 512)
                {
                    int n = ns.Read(fullBuffer, ResponseOffset + read, 512 - read);
                    if (n <= 0) return false;
                    read += n;
                }
                return true;
            }
            catch { return false; }
        }

        public void Close()
        {
            try { _view?.Dispose(); } catch { }
            try { _mmf?.Dispose(); } catch { }
            try { _backingStream?.Dispose(); } catch { }
            _view = null;
            _mmf = null;
            _backingStream = null;
        }

        public void Dispose() => Close();
    }
}
