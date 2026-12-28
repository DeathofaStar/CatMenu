using UnityEngine;

namespace CatMenu.UI.Tabs
{
    public interface ICatMenuTab
    {
        string Id { get; }
        string Title { get; }
        bool IsAiAccent { get; }
        void Build(RectTransform parent);
        void Refresh();
    }
}
