using CatMenu.Core;
using CatMenu.Diagnostics;
using CatMenu.Features;
using CatMenu.Patches;
using CatMenu.UI.Theme;
using CatMenu.UI.Widgets;
using TMPro;
using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public sealed class HotkeysDiagTab : ICatMenuTab
    {
        public string Id => "hotkeys_diag";
        public string Title => "Hotkeys & Diag";
        public bool IsAiAccent => false;

        private sealed class KeyRowState
        {
            public TextMeshProUGUI Label;
            public TextMeshProUGUI KeyButtonText;
            public HotkeyBinding Bound;
        }

        private TextMeshProUGUI _rebindBanner;
        private TextMeshProUGUI _diagStatus;
        private VirtualScrollList<HotkeyBinding> _keyList;

        public void Build(RectTransform parent)
        {
            PastelWidgets.CreateVerticalScrollView(parent, out var content);

            var hkCard = PastelWidgets.CreateCard("HotkeysCard", content);
            var hdrRow = PastelWidgets.CreateHorizontalRow("HkHeader", hkCard, spacing: 8f);
            PastelWidgets.CreateSectionHeader(hdrRow, "Customizable Hotkeys (Focus-Safe with TMP_InputField)");
            PastelWidgets.CreateButton(hdrRow, "Reset All Defaults", () =>
            {
                foreach (var b in HotkeyManager.Bindings) b.ResetToDefault();
                ToastBus.Push("All hotkeys restored to defaults.");
                Refresh();
            }, minWidth: 146f, height: 25f);

            _rebindBanner = PastelWidgets.CreateLabel(hkCard, "", fontSize: 12f, color: PastelNoirTheme.SakuraLight);
            _keyList = new VirtualScrollList<HotkeyBinding>(hkCard, CreateKeyRow, BindKeyRow, minHeight: 235f);

            var diagCard = PastelWidgets.CreateCard("DiagnosticsCard", content, sakuraBorder: false);
            PastelWidgets.CreateSectionHeader(diagCard, "IL2CPP Reflection Dumper (Dump Sets 1–7) & Harmony Health", iceGradient: true);
            _diagStatus = PastelWidgets.CreateLabel(diagCard, "", fontSize: 12f, color: PastelNoirTheme.SoftCreamText);

            var dumpRow1 = PastelWidgets.CreateHorizontalRow("DumpBtns1", diagCard, spacing: 6f);
            PastelWidgets.CreateButton(dumpRow1, "Dump Set 1 (Core)", () => { Dumper.DumpKeyClasses(); ToastBus.Push("Wrote key_classes.txt"); }, minWidth: 132f);
            PastelWidgets.CreateButton(dumpRow1, "Dump Set 2 (Accords)", () => { Dumper.DumpKeyClasses2(); ToastBus.Push("Wrote key_classes_2.txt"); }, minWidth: 146f);
            PastelWidgets.CreateButton(dumpRow1, "Dump Set 3 (Yard)", () => { Dumper.DumpKeyClasses3(); ToastBus.Push("Wrote key_classes_3.txt + all_types.txt"); }, minWidth: 132f);
            PastelWidgets.CreateButton(dumpRow1, "Dump Set 4 (Events)", () => { Dumper.DumpKeyClasses4(); ToastBus.Push("Wrote key_classes_4.txt"); }, minWidth: 142f);

            var dumpRow2 = PastelWidgets.CreateHorizontalRow("DumpBtns2", diagCard, spacing: 6f);
            PastelWidgets.CreateButton(dumpRow2, "Dump Set 5 (Trials/Walls)", () => { Dumper.DumpKeyClasses5(); ToastBus.Push("Wrote key_classes_5.txt"); }, minWidth: 168f);
            PastelWidgets.CreateButton(dumpRow2, "Dump Set 6 (Co-Op/Steam)", () => { Dumper.DumpKeyClasses6(); ToastBus.Push("Wrote key_classes_6.txt"); }, palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 176f);
            PastelWidgets.CreateButton(dumpRow2, "Dump Set 7 (AI & Save Firewall)", () => { Dumper.DumpKeyClasses7(); ToastBus.Push("Wrote key_classes_7_ai.txt"); }, palette: PastelNoirTheme.SakuraAccentButtonColors, minWidth: 214f);

            Refresh();
        }

        public void Refresh()
        {
            if (_rebindBanner != null)
            {
                _rebindBanner.text = HotkeyManager.RebindingTarget != null
                    ? $"Press any key for '{HotkeyManager.RebindingTarget.Label}' (Esc to cancel, Backspace/Delete to unbind)..."
                    : "Click a key pill to rebind. Hotkeys automatically pause while typing in search, numeric, or Copilot chat inputs.";
            }

            _keyList?.SetItems(HotkeyManager.Bindings);

            if (_diagStatus != null)
            {
                _diagStatus.text =
                    $"Dump Output Dir: {Dumper.OutDir}\n" +
                    $"AI Vault Dir: {AiVaultStore.VaultRoot} · SaveRealm: {SaveRealmManager.Current}\n" +
                    $"Harmony Patch Groups Registered: {PatchRegistry.Health.Count} (0 PlaceWall / 0 IsLockedNow hooks)";
            }
        }

        private VirtualScrollList<HotkeyBinding>.RowHandle CreateKeyRow(RectTransform parent)
        {
            var row = PastelWidgets.CreateHorizontalRow("KeyRow", parent, spacing: 8f, minHeight: 26f);
            var st = new KeyRowState { Label = PastelWidgets.CreateLabel(row, "", fontSize: 12.5f) };
            var (_, btnTxt, _) = PastelWidgets.CreateButton(row, "(none)", () =>
            {
                if (st.Bound != null)
                {
                    HotkeyManager.RebindingTarget = st.Bound;
                    Refresh();
                }
            }, palette: PastelNoirTheme.IceAccentButtonColors, minWidth: 112f, height: 24f);
            st.KeyButtonText = btnTxt;

            PastelWidgets.CreateButton(row, "Default", () =>
            {
                st.Bound?.ResetToDefault();
                Refresh();
            }, minWidth: 68f, height: 24f);

            return new VirtualScrollList<HotkeyBinding>.RowHandle { Root = row, State = st };
        }

        private static void BindKeyRow(HotkeyBinding item, VirtualScrollList<HotkeyBinding>.RowHandle handle)
        {
            var st = (KeyRowState)handle.State;
            st.Bound = item;
            bool waiting = HotkeyManager.RebindingTarget == item;
            st.Label.text = item.Label + (item.AllowedInCoop ? " <color=#B8F2E6>[Co-Op Safe]</color>" : "");
            st.KeyButtonText.text = waiting ? "Press key..." : item.DisplayText;
            st.KeyButtonText.color = waiting ? PastelNoirTheme.SakuraPink : PastelNoirTheme.SoftCreamText;
        }
    }
}
