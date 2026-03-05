using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using VXChat.Models;

namespace VXChat.Presentation;

public sealed partial class RoomListPanel : UserControl
{
    private ListView? _roomListView;

    public RoomListPanel()
    {
        this.InitializeComponent();
        this.DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (args.NewValue is BindableMainModel model)
        {
            model.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(BindableMainModel.SelectedRoom))
                    SyncSelectedRoom(model);
            };
        }
    }

    private void OnRoomListLoaded(object sender, RoutedEventArgs e)
    {
        _roomListView = sender as ListView;
        if (DataContext is BindableMainModel model)
            SyncSelectedRoom(model);
    }

    private void SyncSelectedRoom(BindableMainModel model)
    {
        if (_roomListView is null) return;

        // SelectedRoom is a BindableMatrixRoom wrapper; read its Id
        var selectedRoom = model.SelectedRoom;
        var selectedId = (selectedRoom as dynamic)?.Id as string;

        if (selectedId is not null)
        {
            foreach (var item in _roomListView.Items)
            {
                var itemId = (item as dynamic)?.Id as string;
                if (itemId == selectedId)
                {
                    _roomListView.SelectedItem = item;
                    return;
                }
            }
        }

        _roomListView.SelectedItem = null;
    }

    private void OnRoomClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MatrixRoom room && DataContext is BindableMainModel model)
        {
            model.SelectRoom.Execute(room);

            // In narrow mode, navigate to timeline
            if (this.FindParentMainPage() is { } mainPage)
                mainPage.NavigateToTimeline();
        }
    }

    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is MatrixRoom room)
        {
            DragState.DraggedRoom = room;
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Link;
        }
    }
}
