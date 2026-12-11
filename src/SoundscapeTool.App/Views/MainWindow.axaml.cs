using System.Xml;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using SoundscapeTool.App.Controls;
using SoundscapeTool.App.Services;
using SoundscapeTool.App.ViewModels;
using SoundscapeTool.Core.Editing;

namespace SoundscapeTool.App.Views;

public partial class MainWindow : Window, IDialogs
{
    /// <summary>
    /// KeyValues colouring. Rules use the colours of the visual editor (loop, random, nested); keys are grouped by what they
    /// control. Keys are matched as whole quoted words, and they are only coloured as keys when a value follows on the line.
    /// </summary>
    private const string KeyValuesSyntax = """
        <SyntaxDefinition name="KeyValues" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
          <Color name="Comment" foreground="#6A9955" />
          <Color name="String" foreground="#CE9178" />
          <Color name="Conditional" foreground="#C586C0" />
          <Color name="Brace" foreground="#E6A23C" fontWeight="bold" />
          <Color name="Loop" foreground="#4DB6C2" fontWeight="bold" />
          <Color name="Random" foreground="#E6A23C" fontWeight="bold" />
          <Color name="Nested" foreground="#9D84E3" fontWeight="bold" />
          <Color name="RndWave" foreground="#F2CD7A" fontWeight="bold" />
          <Color name="Sound" foreground="#7FB6E8" />
          <Color name="Timing" foreground="#8FCB7D" />
          <Color name="File" foreground="#DCDCAA" />
          <Color name="Effect" foreground="#E18AB4" />
          <RuleSet ignoreCase="true">
            <Span color="Comment" begin="//" />
            <Span color="Conditional" begin="\[" end="\]" />
            <Rule color="Loop">"playlooping"(?=\s*($|\{|//))</Rule>
            <Rule color="Random">"playrandom"(?=\s*($|\{|//))</Rule>
            <Rule color="Nested">"playsoundscape"(?=\s*($|\{|//))</Rule>
            <Rule color="RndWave">"rndwave"(?=\s*($|\{|//))</Rule>
            <Rule color="Sound">"(volume|pitch|soundlevel|attenuation)"(?=\s+\S)</Rule>
            <Rule color="Timing">"(time|position|positionoverride|ambientpositionoverride|suppress_on_restore)"(?=\s+\S)</Rule>
            <Rule color="File">"(wave|name)"(?=\s+\S)</Rule>
            <Rule color="Effect">"(dsp|dsp_player|dsp_volume|soundmixer)"(?=\s+\S)</Rule>
            <Rule color="String">&quot;[^&quot;]*&quot;?</Rule>
            <Rule color="Brace">[{}]</Rule>
          </RuleSet>
        </SyntaxDefinition>
        """;

    /// <summary>A game sound path (relative to sound/) dragged from the Asset Browser; the Effects Studio accepts it too.</summary>
    public static readonly DataFormat<string> WaveFormat = DataFormat.CreateStringApplicationFormat("SoundscapeToolWave");

    private bool _closeConfirmed;
    private EditorView? _shownView;
    private bool _settingText;
    private Point? _dragStart;
    private AssetItem? _dragItem;

    public MainWindow()
    {
        InitializeComponent();
        using (var reader = XmlReader.Create(new StringReader(KeyValuesSyntax)))
        {
            TextEditor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
        }

        TextEditor.Options.ConvertTabsToSpaces = false;
        TextEditor.Options.IndentationSize = 4;
        Assist = new ScriptEditorAssist(TextEditor, context => Vm?.Complete(context) ?? Array.Empty<Suggestion>());
        TextEditor.TextChanged += (_, _) =>
        {
            if (!_settingText && DataContext is MainViewModel vm)
            {
                vm.OnEditorTextChanged(TextEditor.Text);
            }
        };

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        LeftTabs.SelectionChanged += OnLeftTabChanged;
        WaveView.ViewportChanged += UpdateWaveScroll;
        // Tunnel, so the editor's own Ctrl+Z/Ctrl+Y win over the window's document undo while the audio editor is open.
        AddHandler(KeyDownEvent, OnAudioEditorKeyDown, RoutingStrategies.Tunnel);
        Closing += OnClosing;
    }

    /// <summary>Completion and other code-editor behaviour of the text view.</summary>
    public ScriptEditorAssist Assist { get; }

    private MainViewModel? Vm => DataContext as MainViewModel;

    // Controls inside the tab pages are looked up by name; the IDE does not always generate fields for them.
    private WaveformControl WaveView => this.FindControl<WaveformControl>("Waveform")!;

    private Avalonia.Controls.Primitives.ScrollBar WaveBar => this.FindControl<Avalonia.Controls.Primitives.ScrollBar>("WaveScroll")!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm is not { } vm)
        {
            return;
        }

        vm.TextReplaced += SetEditorText;
        WaveView.Editor = vm.AudioEditor;
        vm.LayoutResetRequested += ApplyLayout;
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.ShowLeft) or nameof(MainViewModel.ShowRight) or nameof(MainViewModel.ShowBottom))
            {
                ApplyVisibility();
            }

            if (args.PropertyName == nameof(MainViewModel.View))
            {
                ApplyEditorView();
            }
        };
        vm.RecentFiles.CollectionChanged += (_, _) => BuildRecentMenu();
        BuildRecentMenu();
        ApplyLayout();
        ApplyEditorView();
    }

    /// <summary>Gives the whole editor area to the visible view; a hidden view's column must not keep its share.</summary>
    private void ApplyEditorView()
    {
        if (Vm is not { } vm || vm.View == _shownView)
        {
            return;
        }

        _shownView = vm.View;
        var columns = EditorGrid.ColumnDefinitions;
        columns[0].Width = vm.IsVisualVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        columns[2].Width = vm.IsTextVisible ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    }

    // ------------------------------------------------------------------ layout

    private void ApplyLayout()
    {
        if (Vm is not { } vm || _inAudioEditorSession)
        {
            // The session owns the tracks; leaving it restores them from these same settings.
            return;
        }

        BodyGrid.ColumnDefinitions[0].Width = new GridLength(vm.Settings.LeftPanelWidth);
        BodyGrid.ColumnDefinitions[4].Width = new GridLength(vm.Settings.RightPanelWidth);
        CenterGrid.RowDefinitions[2].Height = new GridLength(vm.Settings.BottomPanelHeight);
        ApplyVisibility();
    }

    /// <summary>Collapses hidden panels' grid tracks (remembering their size) so the editor takes the room.</summary>
    private void ApplyVisibility()
    {
        if (Vm is not { } vm || _inAudioEditorSession)
        {
            // The Audio editor session has taken over these tracks; applying the preference now would fight it.
            // OnLeftTabChanged calls this itself, with the up-to-date preference, the moment the session ends.
            return;
        }

        SetTrack(BodyGrid.ColumnDefinitions[0], vm.ShowLeft, vm.Settings.LeftPanelWidth, LeftPanelMin, w => vm.Settings.LeftPanelWidth = w);
        SetTrack(BodyGrid.ColumnDefinitions[4], vm.ShowRight, vm.Settings.RightPanelWidth, RightPanelMin, w => vm.Settings.RightPanelWidth = w);
        BodyGrid.ColumnDefinitions[2].MinWidth = EditorMin;
        BodyGrid.ColumnDefinitions[1].Width = new GridLength(vm.ShowLeft ? 6 : 0);
        BodyGrid.ColumnDefinitions[3].Width = new GridLength(vm.ShowRight ? 6 : 0);
        var bottom = CenterGrid.RowDefinitions[2];
        bottom.MinHeight = vm.ShowBottom ? BottomPanelMin : 0;
        if (vm.ShowBottom)
        {
            if (bottom.Height.Value < 1)
            {
                bottom.Height = new GridLength(vm.Settings.BottomPanelHeight);
            }
        }
        else
        {
            if (bottom.Height.Value >= 1)
            {
                vm.Settings.BottomPanelHeight = bottom.Height.Value;
            }

            bottom.Height = new GridLength(0);
        }

        CenterGrid.RowDefinitions[1].Height = new GridLength(vm.ShowBottom ? 6 : 0);
    }

    // Below these the panels' own controls no longer fit and the splitters stop there.
    private const double LeftPanelMin = 200, RightPanelMin = 260, EditorMin = 360, BottomPanelMin = 170;

    private static void SetTrack(ColumnDefinition column, bool visible, double size, double minimum, Action<double> remember)
    {
        column.MinWidth = visible ? minimum : 0;
        if (visible)
        {
            if (column.Width.Value < 1)
            {
                column.Width = new GridLength(size);
            }
        }
        else
        {
            if (column.Width.Value >= 1)
            {
                remember(column.Width.Value);
            }

            column.Width = new GridLength(0);
        }
    }

    private void RememberLayout()
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (vm.ShowLeft && !_inAudioEditorSession)
        {
            vm.Settings.LeftPanelWidth = BodyGrid.ColumnDefinitions[0].ActualWidth;
        }

        if (vm.ShowRight && !_inAudioEditorSession)
        {
            vm.Settings.RightPanelWidth = BodyGrid.ColumnDefinitions[4].ActualWidth;
        }

        if (vm.ShowBottom)
        {
            vm.Settings.BottomPanelHeight = CenterGrid.RowDefinitions[2].ActualHeight;
        }
    }

    private void BuildRecentMenu()
    {
        if (Vm is not { } vm)
        {
            return;
        }

        var items = vm.RecentFiles.Select(path =>
        {
            var item = new MenuItem { Header = path.Replace("_", "__"), Command = vm.OpenRecentCommand, CommandParameter = path };
            return (object)item;
        }).ToList();
        if (items.Count == 0)
        {
            items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
        }

        RecentMenu.ItemsSource = items;
    }

    // ------------------------------------------------------------------ text editor

    private void SetEditorText(string text)
    {
        if (TextEditor.Text == text)
        {
            return;
        }

        _settingText = true;
        try
        {
            int caret = TextEditor.CaretOffset;
            var scroll = TextEditor.TextArea.TextView.ScrollOffset;
            TextEditor.Document.Text = text;
            TextEditor.CaretOffset = Math.Min(caret, text.Length);
            TextEditor.ScrollToVerticalOffset(scroll.Y);
        }
        finally
        {
            _settingText = false;
        }
    }

    public void RevealInText(int offset, int length)
    {
        Dispatcher.UIThread.Post(() =>
        {
            int max = TextEditor.Document.TextLength;
            if (offset > max)
            {
                return;
            }

            TextEditor.Select(offset, Math.Min(length, max - offset));
            var location = TextEditor.Document.GetLocation(offset);
            TextEditor.ScrollTo(location.Line, location.Column);
        }, DispatcherPriority.Background);
    }

    public void ShowAssets() => LeftTabs.SelectedIndex = 1;

    public void ShowAudioEditor() => LeftTabs.SelectedIndex = AudioEditorTab;

    /// <summary>The preview's toolbar wraps to many lines in a narrow panel: it scrolls there, so the status and the timeline stay in view.</summary>
    private void OnPreviewPaneResized(object? sender, SizeChangedEventArgs e) => PreviewTools.MaxHeight = Math.Max(68, e.NewSize.Height - 95);

    private SpatialPreviewWindow? _spatial;

    /// <summary>Opens the Spatial Preview (one window) and makes it the preview's listener.</summary>
    private void OnOpenSpatialPreview(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (_spatial is null)
        {
            vm.Preview.Spatial.RefreshRules();
            vm.Preview.Spatial.UseInPreviewCommand.Execute(null);
            _spatial = new SpatialPreviewWindow { DataContext = vm.Preview.Spatial };
            _spatial.Closed += (_, _) => _spatial = null;
            _spatial.Show(this);
        }
        else
        {
            _spatial.Activate();
        }
    }

    private EffectsStudioWindow? _effectsStudio;

    /// <summary>Opens the Effects Studio (one window, brought to the front when already open).</summary>
    private void OnOpenEffectsStudio(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm)
        {
            return;
        }

        if (_effectsStudio is null)
        {
            _effectsStudio = new EffectsStudioWindow { DataContext = vm.AudioEditor.Studio };
            _effectsStudio.Closed += (_, _) =>
            {
                vm.AudioEditor.Stop();
                _effectsStudio = null;
            };
            _effectsStudio.Show(this);
        }
        else
        {
            _effectsStudio.Activate();
        }
    }

    private const int AudioEditorTab = 2;
    private bool _inAudioEditorSession;

    /// <summary>
    /// The Audio editor is its own editing session, unrelated to the soundscape rules, the Properties panel or the
    /// Audio preview panel: while its tab is shown, it takes over their room instead of sharing it. Leaving the tab
    /// restores whatever layout (hidden panels included) was in effect before.
    /// </summary>
    private void OnLeftTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source != LeftTabs)
        {
            return;
        }

        var columns = BodyGrid.ColumnDefinitions;
        if (LeftTabs.SelectedIndex == AudioEditorTab)
        {
            _inAudioEditorSession = true;

            // Capture the live widths before collapsing: Settings may be stale (e.g. loaded at startup) if the user
            // dragged a splitter this session without yet closing the window or hiding the panel, and restoring from
            // a stale Settings value on exit would silently undo that resize.
            if (Vm is { } vm)
            {
                if (columns[0].Width.Value >= 1)
                {
                    vm.Settings.LeftPanelWidth = columns[0].Width.Value;
                }

                if (columns[4].Width.Value >= 1)
                {
                    vm.Settings.RightPanelWidth = columns[4].Width.Value;
                }
            }

            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(0);
            columns[2].Width = new GridLength(0);
            columns[3].Width = new GridLength(0);
            columns[4].Width = new GridLength(0);
            // Without this the editor and properties kept their minimum widths and were drawn squeezed beside the audio editor.
            columns[2].MinWidth = 0;
            columns[4].MinWidth = 0;
        }
        else if (_inAudioEditorSession)
        {
            _inAudioEditorSession = false;
            columns[0].Width = new GridLength(0); // so SetTrack below sees it as collapsed and restores its real width
            columns[2].Width = new GridLength(1, GridUnitType.Star);
            ApplyVisibility();
        }
    }

    private void OnWaveZoomIn(object? sender, RoutedEventArgs e) => WaveView.ZoomIn();

    private void OnWaveZoomOut(object? sender, RoutedEventArgs e) => WaveView.ZoomOut();

    private void OnWaveZoomFit(object? sender, RoutedEventArgs e) => WaveView.ZoomFit();

    private void OnWaveZoomSelection(object? sender, RoutedEventArgs e) => WaveView.ZoomToSelection();

    private void OnWaveScroll(object? sender, Avalonia.Controls.Primitives.ScrollEventArgs e) => WaveView.ScrollTo(e.NewValue);

    private void OnSegmentDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual v && v.FindAncestorOfType<TextBox>(includeSelf: true) is null && Vm?.AudioEditor.SelectedSegment is { } segment)
        {
            Vm.AudioEditor.RevealSegmentCommand.Execute(segment);
        }
    }

    /// <summary>Audio editor shortcuts. Typing in a text box keeps its own keys (Ctrl+Z, Delete, Home…).</summary>
    private void OnAudioEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (!_inAudioEditorSession || Vm?.AudioEditor is not { HasClip: true } ed
            || (e.Source is Visual v && (v.FindAncestorOfType<TextBox>(includeSelf: true) is not null || v.FindAncestorOfType<AutoCompleteBox>(includeSelf: true) is not null)))
        {
            return;
        }

        if (e.Key == Key.Space && e.Source is Visual s && s.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return; // keyboard users still press a focused button with Space
        }

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        System.Windows.Input.ICommand? command = (ctrl, shift, e.Key) switch
        {
            (true, false, Key.Z) => ed.UndoCommand,
            (true, false, Key.Y) or (true, true, Key.Z) => ed.RedoCommand,
            (true, false, Key.X) => ed.CutCommand,
            (true, false, Key.C) => ed.CopyCommand,
            (true, false, Key.V) => ed.PasteCommand,
            (false, false, Key.Delete) => ed.DeleteCommand,
            (true, false, Key.T) => ed.TrimCommand,
            (true, false, Key.I) => ed.SplitCommand,
            (true, false, Key.D) => ed.DuplicateSelectionCommand,
            (true, false, Key.L) => ed.SilenceSelectionCommand,
            (true, false, Key.B) => ed.AddAsSoundCommand,
            (true, true, Key.B) => ed.AddAsLoopCommand,
            (false, false, Key.Space) => ed.PlayStopCommand,
            (false, false, Key.Home) => ed.SkipToStartCommand,
            (false, false, Key.End) => ed.SkipToEndCommand,
            _ => null,
        };

        Action? view = (ctrl, shift, e.Key) switch
        {
            (true, false, Key.D1) => WaveView.ZoomIn,
            (true, false, Key.D3) => WaveView.ZoomOut,
            (true, false, Key.F) => WaveView.ZoomFit,
            (true, false, Key.E) => WaveView.ZoomToSelection,
            _ => null,
        };

        if (command is not null)
        {
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }

            e.Handled = true; // even when disabled, so the window's document undo/redo never fires from here
        }
        else if (view is not null)
        {
            view();
            e.Handled = true;
        }
    }

    private void UpdateWaveScroll()
    {
        var vp = WaveView.Viewport;
        WaveBar.Minimum = 0;
        WaveBar.Maximum = Math.Max(0, vp.TotalFrames - vp.VisibleFrames);
        WaveBar.ViewportSize = vp.VisibleFrames;
        WaveBar.SmallChange = vp.VisibleFrames * 0.1;
        WaveBar.LargeChange = vp.VisibleFrames * 0.8;
        WaveBar.Value = vp.StartFrame;
    }

    // ------------------------------------------------------------------ asset drag and drop

    private void OnAssetPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: AssetItem { IsFolder: false } item } control && e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            _dragStart = e.GetPosition(this);
            _dragItem = item;
        }
    }

    private async void OnAssetPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _dragItem is not { } item)
        {
            return;
        }

        // The button was released without a drag (a click): forget it, or merely hovering later would start a drag.
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragStart = null;
            _dragItem = null;
            return;
        }

        var p = e.GetPosition(this);
        if (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) < 8)
        {
            return;
        }

        _dragStart = null;
        _dragItem = null;

        // Picking a sound up silences the Asset Browser's own preview of it (the soundscape preview keeps playing).
        Vm?.Assets.StopPlaybackCommand.Execute(null);
        var entry = new DataTransferItem();
        entry.Set(WaveFormat, item.SoundPath);
        entry.SetText(item.SoundPath);
        var data = new DataTransfer();
        data.Add(entry);
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // Files from Explorer can land anywhere: sounds on the Audio editor's drop zone, .ssp and scripts on the whole window.
        e.DragEffects = (e.DataTransfer.Contains(WaveFormat) && FindDropTarget(e.Source) is not null) || e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        _dragStart = null;
        var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? new List<string>();
        if (Vm is { } main && FindDropTarget(e.Source) is AudioDropTarget && e.DataTransfer.TryGetValue(WaveFormat) is { } soundPath)
        {
            _ = main.AudioEditor.OpenGameSoundAsync(soundPath);
            return;
        }

        if (Vm is { } opener && files.Count > 0)
        {
            // Same rules as the command line: scripts open as documents, a sound goes to the Audio editor, an .ssp replaces the session.
            _ = opener.OpenLaunchFilesAsync(LaunchArguments.Classify(files));
            return;
        }

        if (e.DataTransfer.TryGetValue(WaveFormat) is not { } wave || Vm is not { } vm)
        {
            return;
        }

        switch (FindDropTarget(e.Source))
        {
            case FieldViewModel { IsWave: true } field:
                field.Assign(wave);
                break;
            case WaveItemViewModel item:
                item.Assign(wave);
                break;
            case EditorViewModel:
                vm.AddWaveToSelectedRandom(wave);
                break;
            case RulesDropTarget rules:
                _ = vm.DropWaveOnRulesAsync(wave, rules.Rule);
                break;
        }
    }

    /// <summary>The wave field, rndwave entry or rndwave list under the pointer.</summary>
    private static object? FindDropTarget(object? source)
    {
        RuleViewModel? rule = null;
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is Control { DataContext: RuleViewModel r })
            {
                rule ??= r;
            }

            if (v is Control { Name: "AudioDropZone" })
            {
                return new AudioDropTarget();
            }

            if (v is Control { Name: "RulesDropZone" })
            {
                return new RulesDropTarget(rule);
            }

            if (v is Control { DataContext: FieldViewModel { IsWave: true } field })
            {
                return field;
            }

            if (v is Control { DataContext: WaveItemViewModel wave })
            {
                return wave;
            }

            if (v is Control { Name: "WaveDropZone", DataContext: EditorViewModel editor })
            {
                return editor;
            }
        }

        return null;
    }

    /// <summary>The rule list, with the rule under the pointer (if any).</summary>
    private sealed record RulesDropTarget(RuleViewModel? Rule);

    private sealed record AudioDropTarget;

    private void OnAssetDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.Assets.SelectedItem is { } item)
        {
            Vm.Assets.OpenCommand.Execute(item);
        }
    }

    private void OnReferenceDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.ReferenceLibrary.SelectedEntry is { } entry)
        {
            Vm.ReferenceLibrary.InsertCommand.Execute(entry);
        }
    }

    private void OnProblemDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: DiagnosticItem d })
        {
            Vm?.GoToDiagnosticCommand.Execute(d);
        }
    }

    // ------------------------------------------------------------------ window

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || Vm is not { } vm)
        {
            RememberLayout();
            return;
        }

        e.Cancel = true;
        if (await vm.ConfirmExitAsync())
        {
            _closeConfirmed = true;
            RememberLayout();
            Close();
        }
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    /// <summary>The cards run their command; this just closes the flyout they are in.</summary>
    private void OnAddRuleCard(object? sender, RoutedEventArgs e) => this.FindControl<Button>("AddRuleButton")?.Flyout?.Hide();

    private async void OnAbout(object? sender, RoutedEventArgs e) =>
        await ShowMessageAsync("About Soundscape Tool",
            $"Soundscape Tool {UpdateService.CurrentVersion} — a free, open-source editor for Source Engine soundscapes.\n\n" +
            "Edits soundscape scripts without losing comments, duplicate keys or unknown entries; finds the sounds in your games " +
            "(folders, VPK and GMA); previews soundscapes with a local simulation of the engine's soundscape rules.\n\n" +
            "Built with Avalonia, AvaloniaEdit, NAudio, NLayer and CommunityToolkit.Mvvm (MIT). Not affiliated with Valve.\n\n" +
            "Copyright (C) 2026 Soundscape Tool contributors. Licensed under the GNU AGPL, version 3 or later, " +
            "and distributed without any warranty. See the LICENSE file.");

    // ------------------------------------------------------------------ IDialogs

    public async Task<IReadOnlyList<string>> OpenFilesAsync(string title, bool allowMultiple = true, string? startingFolder = null)
    {
        var start = startingFolder is not null && Directory.Exists(startingFolder)
            ? await StorageProvider.TryGetFolderFromPathAsync(startingFolder)
            : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = allowMultiple,
            SuggestedStartLocation = start,
            FileTypeFilter = title.Contains("progress", StringComparison.OrdinalIgnoreCase)
                ? new[] { new FilePickerFileType("SoundScapeProgress") { Patterns = new[] { "*" + ProgressFile.Extension } }, FilePickerFileTypes.All }
                : title.Contains("sound", StringComparison.OrdinalIgnoreCase) && !title.Contains("soundscape", StringComparison.OrdinalIgnoreCase)
                ? new[] { new FilePickerFileType("Sounds") { Patterns = new[] { "*.wav", "*.mp3" } }, FilePickerFileTypes.All }
                : new[]
                {
                    new FilePickerFileType("Soundscape scripts") { Patterns = new[] { "soundscapes*.txt" } },
                    new FilePickerFileType("Text files") { Patterns = new[] { "*.txt" } },
                    FilePickerFileTypes.All,
                },
        });
        return files.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Select(p => p!).ToList();
    }

    public async Task<string?> OpenFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedName)
    {
        bool progress = suggestedName.EndsWith(ProgressFile.Extension, StringComparison.OrdinalIgnoreCase);
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedName,
            DefaultExtension = progress ? ProgressFile.Extension.TrimStart('.') : "txt",
            ShowOverwritePrompt = true,
            FileTypeChoices = progress
                ? new[] { new FilePickerFileType("SoundScapeProgress") { Patterns = new[] { "*" + ProgressFile.Extension } } }
                : new[] { new FilePickerFileType("Soundscape script") { Patterns = new[] { "*.txt" } } },
        });
        return file?.TryGetLocalPath();
    }

    public async Task<bool?> AskAsync(string title, string message, string yes, string no, bool allowCancel)
    {
        bool? result = null;
        var dialog = CreateDialog(title, message, out var buttons);
        AddButton(buttons, yes, true, () => { result = true; dialog.Close(); });
        AddButton(buttons, no, false, () => { result = false; dialog.Close(); });
        if (allowCancel)
        {
            AddButton(buttons, "Cancel", false, () => { result = null; dialog.Close(); });
        }

        await dialog.ShowDialog(this);
        return !allowCancel && result is null ? false : result;
    }

    public async Task<string?> PromptAsync(string title, string message, string initial)
    {
        string? result = null;
        var dialog = CreateDialog(title, message, out var buttons);
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 12) };
        ((StackPanel)dialog.Content!).Children.Insert(1, box);
        AddButton(buttons, "OK", true, () => { result = box.Text ?? string.Empty; dialog.Close(); });
        AddButton(buttons, "Cancel", false, () => dialog.Close());
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                result = box.Text ?? string.Empty;
                dialog.Close();
            }
        };
        dialog.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        await dialog.ShowDialog(this);
        return result;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var dialog = CreateDialog(title, message, out var buttons);
        AddButton(buttons, "OK", true, () => dialog.Close());
        await dialog.ShowDialog(this);
    }

    public async Task SetClipboardAsync(string text)
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    public async Task<string?> ChooseAsync(string title, string message, IReadOnlyList<DialogChoice> choices)
    {
        string? result = null;
        var dialog = CreateDialog(title, message, out var buttons);
        var list = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 14), MinWidth = 380 };
        foreach (var choice in choices)
        {
            var text = new StackPanel { Spacing = 1 };
            text.Children.Add(new TextBlock { Text = choice.Title, FontWeight = Avalonia.Media.FontWeight.SemiBold });
            text.Children.Add(new TextBlock { Text = choice.Description, FontSize = 11.5, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7 });
            var button = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8) };
            button.Classes.Add("card");
            string id = choice.Id;
            button.Click += (_, _) => { result = id; dialog.Close(); };
            list.Children.Add(button);
        }

        ((StackPanel)dialog.Content!).Children.Insert(1, list);
        AddButton(buttons, "Cancel", false, () => dialog.Close());
        await dialog.ShowDialog(this);
        return result;
    }

    private static Window CreateDialog(string title, string message, out StackPanel buttons)
    {
        buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var content = new StackPanel { Margin = new Thickness(20), Spacing = 0 };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16), MaxWidth = 460 });
        content.Children.Add(buttons);
        return new Window
        {
            Title = title,
            Content = content,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 340,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
    }

    private static void AddButton(StackPanel buttons, string text, bool primary, Action click)
    {
        var button = new Button { Content = text, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = primary };
        if (primary)
        {
            button.Classes.Add("accent");
        }

        button.Click += (_, _) => click();
        buttons.Children.Add(button);
    }
}
