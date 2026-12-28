using System;
using System.Collections.Generic;
using CatMenu.UI.Theme;
using UnityEngine;
using UnityEngine.UI;

namespace CatMenu.UI.Widgets
{
    /// <summary>
    /// Recycled-row virtualized uGUI list inside a smooth ScrollRect so 300+ Cards, Relics, Buildings,
    /// Events, or AI Vault Chronicle entries rebind with zero per-refresh GameObject churn.
    /// </summary>
    public sealed class VirtualScrollList<TItem>
    {
        private readonly RectTransform _content;
        private readonly Func<RectTransform, RowHandle> _createRow;
        private readonly Action<TItem, RowHandle> _bindRow;
        private readonly List<RowHandle> _pool = new List<RowHandle>();
        private readonly int _maxVisiblePool;

        public sealed class RowHandle
        {
            public RectTransform Root;
            public object State;
        }

        public ScrollRect Scroll { get; }

        public VirtualScrollList(
            Transform parent,
            Func<RectTransform, RowHandle> createRow,
            Action<TItem, RowHandle> bindRow,
            float minHeight = 220f,
            int maxPoolRows = 96)
        {
            _createRow = createRow ?? throw new ArgumentNullException(nameof(createRow));
            _bindRow = bindRow ?? throw new ArgumentNullException(nameof(bindRow));
            _maxVisiblePool = Math.Max(16, maxPoolRows);

            var well = PastelWidgets.CreateRect("VirtualListWell", parent);
            var bg = well.gameObject.AddComponent<Graphics.RoundedGlassGraphic>();
            bg.Configure(PastelNoirTheme.SubtleWell, PastelNoirTheme.IceHairline, radius: 7f, thickness: 1f);

            var le = well.gameObject.AddComponent<LayoutElement>();
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;
            le.minHeight = minHeight;
            le.preferredHeight = minHeight;

            Scroll = PastelWidgets.CreateVerticalScrollView(well, out _content);
            var srRt = Scroll.GetComponent<RectTransform>();
            srRt.anchorMin = Vector2.zero;
            srRt.anchorMax = Vector2.one;
            srRt.offsetMin = new Vector2(4f, 4f);
            srRt.offsetMax = new Vector2(-4f, -4f);
        }

        public void SetItems(IReadOnlyList<TItem> items)
        {
            int count = items == null ? 0 : Math.Min(items.Count, _maxVisiblePool);
            while (_pool.Count < count)
            {
                var row = _createRow(_content);
                _pool.Add(row);
            }

            for (int i = 0; i < _pool.Count; i++)
            {
                bool active = i < count;
                if (_pool[i].Root != null && _pool[i].Root.gameObject.activeSelf != active)
                    _pool[i].Root.gameObject.SetActive(active);
                if (active)
                    _bindRow(items[i], _pool[i]);
            }
        }
    }
}
