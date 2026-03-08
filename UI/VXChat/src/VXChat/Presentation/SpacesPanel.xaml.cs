using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VXChat.Models;
using VXChat.Services;
using System.Collections.Immutable;

namespace VXChat.Presentation;

[Microsoft.UI.Xaml.Data.Bindable]
public class SpaceNodeViewModel
{
    public SpaceNode Node { get; }
    public string Name { get; }
    public string AvatarInitial { get; }
    public string AvatarColor { get; }
    public bool HasChildren { get; }
    public bool IsExpanded { get; set; }
    public int Depth { get; }

    public double AvatarSize => Depth == 0 ? 32 : 24;
    public double AvatarFontSize => Depth == 0 ? 14 : 11;
    public CornerRadius AvatarRadius => new(AvatarSize / 2);

    // Depth 0: no extra indent (chevron col + avatar col = same x as quick links)
    // Depth 1+: indent 20px per level beyond 0
    public Thickness RowPadding => new(Depth * 20, 0, 12, 0);

    public Visibility ChevronVisibility => HasChildren ? Visibility.Visible : Visibility.Collapsed;
    public string ChevronGlyph => IsExpanded ? "\uE972" : "\uE974";

    public double NameFontSize => Depth == 0 ? 14 : 12;
    public string NameForeground => Depth == 0 ? "#FFE0E0E0" : "#FF8D99A5";

    public SpaceNodeViewModel(SpaceNode node, int depth)
    {
        Node = node;
        Name = node.Name;
        AvatarInitial = node.AvatarInitial;
        AvatarColor = node.AvatarColor;
        HasChildren = node.Children.Count > 0;
        IsExpanded = false;
        Depth = depth;
    }
}

public sealed partial class SpacesPanel : UserControl
{
    private readonly List<SpaceNodeViewModel> _allNodes = new();

    public SpacesPanel()
    {
        this.InitializeComponent();
        this.Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not BindableMainModel) return;

        var service = new MockDataService();
        var spaces = await service.GetSpaces(CancellationToken.None);

        _allNodes.Clear();
        foreach (var space in spaces)
            BuildAllNodes(space, 0);

        RefreshVisibleNodes();
    }

    private void BuildAllNodes(SpaceNode node, int depth)
    {
        _allNodes.Add(new SpaceNodeViewModel(node, depth));
        foreach (var child in node.Children)
            BuildAllNodes(child, depth + 1);
    }

    private void RefreshVisibleNodes()
    {
        var visible = new List<SpaceNodeViewModel>();

        foreach (var vm in _allNodes)
        {
            if (IsHiddenByCollapsedAncestor(vm))
                continue;
            visible.Add(vm);
        }

        SpaceTree.ItemsSource = visible;
    }

    private bool IsHiddenByCollapsedAncestor(SpaceNodeViewModel vm)
    {
        var idx = _allNodes.IndexOf(vm);
        var targetDepth = vm.Depth;

        for (int i = idx - 1; i >= 0; i--)
        {
            var ancestor = _allNodes[i];
            if (ancestor.Depth < targetDepth)
            {
                if (!ancestor.IsExpanded)
                    return true;
                targetDepth = ancestor.Depth;
            }
            if (ancestor.Depth == 0)
                break;
        }
        return false;
    }

    private void OnChevronClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        var vm = (btn.Tag as SpaceNodeViewModel) ?? (btn.DataContext as SpaceNodeViewModel);
        if (vm is not null)
        {
            vm.IsExpanded = !vm.IsExpanded;
            RefreshVisibleNodes();
        }
    }

    private void OnHomeClicked(object sender, RoutedEventArgs e)
    {
        if (DataContext is BindableMainModel model)
        {
            model.SelectSpace.Execute(HomeSpace.Node);

            if (this.FindParentMainPage() is { } mainPage)
            {
                mainPage.HideWebView();
                mainPage.NavigateToRoomList();
            }
        }
    }

    private void OnVerjiWebClicked(object sender, RoutedEventArgs e)
    {
        if (this.FindParentMainPage() is { } mainPage)
            mainPage.ShowWebView("https://wid.staging.verji.app/");
    }

    private void OnSpaceNodeClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || DataContext is not BindableMainModel model) return;
        var vm = (btn.Tag as SpaceNodeViewModel) ?? (btn.DataContext as SpaceNodeViewModel);
        if (vm is not null)
        {
            var topLevel = FindTopLevelAncestor(vm.Node);
            if (topLevel is not null)
            {
                model.SelectSpace.Execute(topLevel);

                if (this.FindParentMainPage() is { } mainPage)
                {
                    mainPage.HideWebView();
                    mainPage.NavigateToRoomList();
                }
            }
        }
    }

    private SpaceNode? FindTopLevelAncestor(SpaceNode target)
    {
        foreach (var vm in _allNodes)
        {
            if (vm.Depth == 0 && ContainsNode(vm.Node, target.Id))
                return vm.Node;
        }
        return null;
    }

    private static bool ContainsNode(SpaceNode root, string targetId)
    {
        if (root.Id == targetId) return true;
        return root.Children.Any(c => ContainsNode(c, targetId));
    }
}
