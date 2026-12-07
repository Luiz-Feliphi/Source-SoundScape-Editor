using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SoundscapeTool.App.ViewModels;

namespace SoundscapeTool.App.Views;

/// <summary>
/// The Effects Studio, a separate resizable window over the Audio editor (its DataContext is the editor's studio).
/// Sounds dragged from the Asset Browser or Explorer drop anywhere on it and join the Sources list; entries of that list reorder by dragging.
/// </summary>
public partial class EffectsStudioWindow : Window
{
    /// <summary>An entry of the Sources list being moved (its index); only this window reads it.</summary>
    public static readonly DataFormat<string> SourceFormat = DataFormat.CreateStringApplicationFormat("SoundscapeToolStudioSource");

    private Point? _dragStart;
    private StudioSource? _dragSource;

    public EffectsStudioWindow()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => EndDragFeedback());
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += OnKeyDown;
    }

    /// <summary>Ctrl+Z / Ctrl+Y here undo and redo the editor's last Apply (text boxes keep their own undo).</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || e.Source is TextBox || (e.Source as Visual)?.FindAncestorOfType<TextBox>() is not null)
        {
            return;
        }

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        System.Windows.Input.ICommand? command = (ctrl, shift, e.Key) switch
        {
            (true, false, Key.Z) => vm.Editor.UndoCommand,
            (true, false, Key.Y) or (true, true, Key.Z) => vm.Editor.RedoCommand,
            _ => null,
        };
        if (command is not null)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
                vm.RefreshAfterUndo();
            }

            e.Handled = true;
        }
    }

    private EffectsStudioViewModel? Vm => DataContext as EffectsStudioViewModel;

    private Border Zone => this.FindControl<Border>("SourcesZone")!;

    private ListBox List => this.FindControl<ListBox>("SourcesList")!;

    /// <summary>The sounds a drag carries: a game sound from the Asset Browser and/or files from Explorer.</summary>
    internal static List<(string Path, bool IsGameSound)> Payload(IDataTransfer data)
    {
        var items = new List<(string, bool)>();
        if (data.TryGetValue(MainWindow.WaveFormat) is { Length: > 0 } wave)
        {
            items.Add((wave, true));
        }

        foreach (var file in data.TryGetFiles() ?? Array.Empty<IStorageItem>())
        {
            if (file.TryGetLocalPath() is { } path)
            {
                items.Add((path, false));
            }
        }

        return items;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (Vm is not { } vm)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        AutoScroll(e);
        bool reorder = e.DataTransfer.Contains(SourceFormat);
        bool valid = reorder || Payload(e.DataTransfer).Any(p => EffectsStudioViewModel.IsSupported(p.Path, p.IsGameSound));
        e.DragEffects = !valid ? DragDropEffects.None : reorder ? DragDropEffects.Move : DragDropEffects.Copy;
        Zone.Classes.Set("dropok", valid);
        Zone.Classes.Set("dropbad", !valid);
        vm.SetDropIndex(valid ? InsertIndex(e) : null);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        int index = InsertIndex(e);
        EndDragFeedback();
        if (Vm is not { } vm)
        {
            return;
        }

        if (e.DataTransfer.TryGetValue(SourceFormat) is { } moved)
        {
            if (int.TryParse(moved, out int from) && from >= 0 && from < vm.Sources.Count)
            {
                vm.MoveSource(vm.Sources[from], index);
            }

            return;
        }

        await vm.AddSourcesAsync(Payload(e.DataTransfer), index);
    }

    private void EndDragFeedback()
    {
        Zone.Classes.Set("dropok", false);
        Zone.Classes.Set("dropbad", false);
        Vm?.SetDropIndex(null);
    }

    /// <summary>Where a drop inserts: before the entry under the pointer (after it in its lower half); the end anywhere else.</summary>
    private int InsertIndex(DragEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return 0;
        }

        for (var v = e.Source as Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is ListBoxItem { DataContext: StudioSource source } row)
            {
                int i = vm.Sources.IndexOf(source);
                return e.GetPosition(row).Y > row.Bounds.Height / 2 ? i + 1 : i;
            }
        }

        return vm.Sources.Count;
    }

    /// <summary>Scrolls the Sources list while a drag hovers near its top or bottom edge.</summary>
    private void AutoScroll(DragEventArgs e)
    {
        if (!List.IsVisible || List.FindDescendantOfType<ScrollViewer>() is not { } scroll)
        {
            return;
        }

        const double edge = 20;
        var p = e.GetPosition(List);
        if (p.X < 0 || p.X > List.Bounds.Width)
        {
            return;
        }

        if (p.Y is > -edge and < edge)
        {
            scroll.Offset = scroll.Offset.WithY(Math.Max(0, scroll.Offset.Y - 12));
        }
        else if (p.Y > List.Bounds.Height - edge && p.Y < List.Bounds.Height + edge)
        {
            scroll.Offset = scroll.Offset.WithY(scroll.Offset.Y + 12);
        }
    }

    private void OnSourcePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: StudioSource source } control && e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            _dragStart = e.GetPosition(this);
            _dragSource = source;
        }
    }

    private async void OnSourcePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _dragSource is not { } source || Vm is not { } vm)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragStart = null; // the button came up without a drag (a click)
            _dragSource = null;
            return;
        }

        var p = e.GetPosition(this);
        if (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) < 8)
        {
            return;
        }

        _dragStart = null;
        _dragSource = null;
        var entry = new DataTransferItem();
        entry.Set(SourceFormat, vm.Sources.IndexOf(source).ToString(System.Globalization.CultureInfo.InvariantCulture));
        var data = new DataTransfer();
        data.Add(entry);
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        EndDragFeedback();
    }

    private void OnSourceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is { SelectedSource: { } source } vm)
        {
            vm.UseSourceCommand.Execute(source);
        }
    }
}
