using System;
using System.Collections.Generic;
using CatMenu.AI;
using CatMenu.Core;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Overlays
{
    /// <summary>
    /// Live Conversational Coach Chat Drawer inside Pastel Noir uGUI.
    /// Synchronizes seamlessly with `CognitiveTelemetryHub` &amp; `opencode` (`chat_bridge.py`):
    /// answers "What are you thinking?", "Why column 4?", and applies live tactical steering directives.
    /// </summary>
    public sealed class LiveCoachChatDrawer
    {
        private readonly List<string> _transcript = new List<string>
        {
            "<color=#FFB3D9>=^･^= CatMenu Copilot:</color> Ask me <i>'What are you thinking?'</i>, <i>'Why that move?'</i>, or type <i>'Steer: focus haste column'</i>!"
        };

        private RectTransform _container;
        private TextMeshProUGUI _transcriptLabel;
        private TMP_InputField _chatInput;
        private string _lastSeenExternalReply = "";

        public bool IsOpen
        {
            get => _container != null && _container.gameObject.activeSelf;
            set { if (_container != null) _container.gameObject.SetActive(value); }
        }

        public void Build(Transform parent)
        {
            _container = PastelWidgets.CreateCard("LiveCoachChatDrawer", parent, spacing: 6f, pad: 10, sakuraBorder: true);
            PastelWidgets.CreateSectionHeader(_container, "=^･^= Live Conversational Copilot (Synced with OpenCode MCP)");

            var logWell = PastelWidgets.CreateCard("TranscriptWell", _container, spacing: 4f, pad: 8, sakuraBorder: false);
            _transcriptLabel = PastelWidgets.CreateLabel(logWell, string.Join("\n", _transcript), fontSize: 12f, color: PastelNoirTheme.SoftCreamText);

            var quickRow = PastelWidgets.CreateHorizontalRow("QuickPrompts", _container, spacing: 6f, minHeight: 26f);
            PastelWidgets.CreateButton(quickRow, "What are you thinking?", () => SubmitUserMessage("What are you thinking?"), minWidth: 152f, height: 25f, fontSize: 11.5f);
            PastelWidgets.CreateButton(quickRow, "Why top move vs #2?", () => SubmitUserMessage("Why did you pick move 1 instead of move 2?"), minWidth: 144f, height: 25f, fontSize: 11.5f);
            PastelWidgets.CreateButton(quickRow, "Steer: Haste Col", () => SubmitUserMessage("Steer: prioritize Permanent +15% Haste column and Accords"), palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 126f, height: 25f, fontSize: 11.5f);
            PastelWidgets.CreateButton(quickRow, "Steer: Shield Walls", () => SubmitUserMessage("Steer: save supply for defensive walls against Carrion Walkers"), palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 136f, height: 25f, fontSize: 11.5f);

            var inputRow = PastelWidgets.CreateHorizontalRow("ChatInputRow", _container, spacing: 6f, minHeight: 28f);
            _chatInput = PastelWidgets.CreateInputField(
                inputRow,
                "Ask CatMenu Copilot or type a coaching directive...",
                onSubmitted: txt =>
                {
                    if (!string.IsNullOrWhiteSpace(txt))
                    {
                        SubmitUserMessage(txt);
                        _chatInput.text = "";
                    }
                },
                minWidth: 260f,
                height: 28f);

            PastelWidgets.CreateButton(
                inputRow,
                "Send",
                () =>
                {
                    if (!string.IsNullOrWhiteSpace(_chatInput.text))
                    {
                        SubmitUserMessage(_chatInput.text);
                        _chatInput.text = "";
                    }
                },
                palette: PastelNoirTheme.SakuraAccentButtonColors,
                minWidth: 74f,
                height: 28f);
        }

        public void Refresh()
        {
            string extReply = CognitiveTelemetryHub.ActiveControl?.LatestAssistantReply ?? "";
            if (!string.IsNullOrWhiteSpace(extReply) && extReply != _lastSeenExternalReply)
            {
                _lastSeenExternalReply = extReply;
                AppendMessage($"<color=#A8D8FF>=^･^= OpenCode Copilot:</color> {extReply}");
            }
        }

        public void SubmitUserMessage(string raw)
        {
            string msg = (raw ?? "").Trim();
            if (msg.Length == 0) return;

            AppendMessage($"<color=#F7F4FA><b>You:</b></color> {msg}");

            string low = msg.ToLowerInvariant();
            var frame = CognitiveTelemetryHub.LatestFrame;

            if (low.StartsWith("steer:") || low.Contains("prioritize") || low.Contains("save supply") || low.Contains("focus"))
            {
                string dir = msg.StartsWith("steer:", StringComparison.OrdinalIgnoreCase) ? msg.Substring(6).Trim() : msg;
                var vec = new float[]
                {
                    low.Contains("aggro") || low.Contains("attack") || low.Contains("rush") ? 1f : 0f,
                    low.Contains("haste") || low.Contains("column") || low.Contains("accord") ? 1f : 0f,
                    low.Contains("wall") || low.Contains("shield") || low.Contains("save") ? 1f : 0f
                };
                var ctrl = new CognitiveControlPayload
                {
                    CommandSeq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Command = "steer",
                    DirectiveText = dir,
                    SteeringVector3 = vec,
                    ExpiresAtUnixSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 180,
                    RemainingNodesTtl = 1
                };
                CognitiveTelemetryHub.ApplyControlPayload(ctrl);
                try { AiVaultStore.AtomicWriteText(CognitiveTelemetryHub.ControlJsonPath, System.Text.Json.JsonSerializer.Serialize(ctrl)); } catch { }
                AppendMessage($"<color=#B8F2E6>=^･^= Copilot:</color> Applied live steering bias <b>'{dir}'</b> (TTL 180s). HUD & planner priors updated!");
                return;
            }

            if (low.Contains("why") || low.Contains("instead"))
            {
                if (frame.TopCandidates != null && frame.TopCandidates.Count >= 2)
                {
                    var c1 = frame.TopCandidates[0];
                    var c2 = frame.TopCandidates[1];
                    string tags = c1.CausalTags.Count > 0 ? string.Join(", ", c1.CausalTags) : "superior expected value";
                    AppendMessage(
                        $"<color=#FFB3D9>=^･^= Copilot:</color> Chose <b>{c1.Action}</b> (Q={c1.QValue:0.000}, ΔWin {c1.DeltaWinPct:+0.0;-0.0;0.0}%) " +
                        $"over <b>{c2.Action}</b> (Q={c2.QValue:0.000}) due to {tags}. 3s forecast: {c1.Forecast3s}.");
                }
                else
                {
                    AppendMessage($"<color=#FFB3D9>=^･^= Copilot:</color> {frame.TacticalHeadline} · P(Win Fight)={frame.PWinFight * 100f:0.1}%.");
                }
                return;
            }

            string bestMove = frame.TopCandidates != null && frame.TopCandidates.Count > 0
                ? $"{frame.TopCandidates[0].Action} ({frame.TopCandidates[0].DeltaWinPct:+0.0;-0.0;0.0}% ΔWin)"
                : "evaluating board";
            AppendMessage(
                $"<color=#FFB3D9>=^･^= Copilot [{SaveRealmManager.Current}]:</color> {frame.TacticalHeadline} — " +
                $"P(Win Fight) <b>{frame.PWinFight * 100f:0.1}%</b>, P(Win Run) <b>{frame.PWinRun * 100f:0.1}%</b>, " +
                $"CVaR KeepHP <b>{frame.CvarKeepHp:0}</b>. Top line: <b>{bestMove}</b>.");
        }

        private void AppendMessage(string formatted)
        {
            _transcript.Add(formatted);
            while (_transcript.Count > 7)
                _transcript.RemoveAt(0);
            if (_transcriptLabel != null)
                _transcriptLabel.text = string.Join("\n", _transcript);
        }
    }
}
