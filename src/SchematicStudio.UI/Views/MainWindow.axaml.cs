using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using SchematicStudio.Renderer3D.Camera;
using SchematicStudio.SchematicReader;
using SchematicStudio.UI.ViewModels;

namespace SchematicStudio.UI.Views;

public partial class MainWindow : Window, IDialogService
{
    private MainWindowViewModel? _vm;
    private GridLength _leftWidth = new(340);
    private GridLength _rightWidth = new(310);
    private GridLength _bottomHeight = new(200);

    public MainWindow()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        RecentMenu.SubmenuOpened += (_, _) => BuildRecentMenu();
        Viewport.DiagnosticMessage += msg => _vm?.Log(LogLevel.Info, msg);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.SchematicChanged -= OnSchematicChanged;
            _vm.HiddenPaletteChanged -= OnHiddenChanged;
            _vm.HighlightRequested -= OnHighlightRequested;
            _vm.DisplayChanged -= OnDisplayChanged;
        }
        _vm = DataContext as MainWindowViewModel;
        if (_vm is null) return;

        _vm.Dialogs = this;
        _vm.SchematicChanged += OnSchematicChanged;
        _vm.HiddenPaletteChanged += OnHiddenChanged;
        _vm.HighlightRequested += OnHighlightRequested;
        _vm.DisplayChanged += OnDisplayChanged;
        _vm.ModelEdited += positions => Viewport.UpdatePositions(positions);
        _vm.SelectionDisplayChanged += (blocks, primary, region) => Viewport.SetSelectionDisplay(blocks, primary, region);
        _vm.HiddenPositionsChanged += hidden => Viewport.SetHiddenPositions(hidden);
        _vm.OriginMarkerChanged += origin => Viewport.SetOriginMarker(origin);
        // El Registro muestra la línea nueva (antes había que bajar a mano para ver, p. ej., el comando de carga).
        _vm.LogEntries.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems?[^1] is { } added)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(added), Avalonia.Threading.DispatcherPriority.Background);
        };
        Viewport.BlockClicked += (_, e) => _vm?.OnBlockClicked(e.Block, e.Normal, e.Modifiers);
        Viewport.AddHandler(KeyDownEvent, OnViewportKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        // Los mismos atajos desde cualquier parte de la ventana (pestañas, listas, paneles), salvo al escribir texto.
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Bubble);
        Viewport.SelectionChanged += (_, pos) => _vm?.OnBlockSelected(pos);
        Viewport.HoverChanged += (_, pos) => _vm?.OnBlockHovered(pos);

        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.O, KeyModifiers.Control), Command = _vm.OpenFileCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.K, KeyModifiers.Control), Command = _vm.ConvertCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.E, KeyModifiers.Control), Command = _vm.ExportCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.S, KeyModifiers.Control), Command = _vm.SaveProjectCommand });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.S, KeyModifiers.Control | KeyModifiers.Shift), Command = _vm.SaveProjectAsCommand });

        var s = _vm.Settings;
        _leftWidth = new GridLength(Math.Clamp(s.LeftPanelWidth, 180, 600));
        _rightWidth = new GridLength(Math.Clamp(s.RightPanelWidth, 220, 700));
        _bottomHeight = new GridLength(Math.Clamp(s.BottomPanelHeight, 100, 600));
        MainGrid.ColumnDefinitions[0].Width = _leftWidth;
        MainGrid.ColumnDefinitions[4].Width = _rightWidth;
        RootGrid.RowDefinitions[2].Height = _bottomHeight;
        SetGrid(s.ShowGrid);
        SetAxes(s.ShowAxes);
        SetBounds(s.ShowBounds);
        SetTextures(s.ShowTextures);
        _vm.ModelsLoaded += () => Viewport.Refresh();
    }

    private bool _closeConfirmed;

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && _vm is { IsDirty: true })
        {
            e.Cancel = true;
            if (await _vm.ConfirmCloseAsync())
            {
                _closeConfirmed = true;
                Close();
            }
            return;
        }
        if (_vm is not null)
        {
            if (LeftPanel.IsVisible) _vm.Settings.LeftPanelWidth = MainGrid.ColumnDefinitions[0].ActualWidth;
            if (RightPanel.IsVisible) _vm.Settings.RightPanelWidth = MainGrid.ColumnDefinitions[4].ActualWidth;
            if (BottomPanel.IsVisible) _vm.Settings.BottomPanelHeight = RootGrid.RowDefinitions[2].ActualHeight;
            _vm.SaveSettings();
        }
        base.OnClosing(e);
    }

    // ---------- Puente ViewModel ↔ visor ----------

    private void OnSchematicChanged(Core.Model.Schematic? s)
    {
        Viewport.LoadSchematic(s);
        Viewport.Focus();
    }

    /// <summary>Muestra la construcción original, la convertida o la comparación coloreada por estado.</summary>
    private void OnDisplayChanged()
    {
        if (_vm is null) return;
        var colors = _vm.Mode == DisplayMode.Comparison ? _vm.ComparisonColors() : null;
        Viewport.LoadSchematic(_vm.DisplayedSchematic, keepCamera: true, colorOverride: colors);
        _vm.RefreshSelectionDisplay();
        if (_vm.HasConversion && _vm.Mode != DisplayMode.Original) BottomTabs.SelectedItem = ConversionsTab;
    }

    /// <summary>
    /// Atajos del editor fuera del visor. Antes solo funcionaban con el visor enfocado: tras hacer clic en una
    /// pestaña o lista, Ctrl+D, Ctrl+Z, Supr… no hacían nada aunque el menú los anuncia. No se aplican mientras se
    /// escribe en un cuadro de texto (ahí Ctrl+C, Ctrl+Z o Supr son del propio texto).
    /// </summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Source is Visual v && (v is TextBox || v.FindAncestorOfType<TextBox>() is not null)) return;
        OnViewportKeyDown(sender, e);
    }

    /// <summary>Atajos del editor con el visor enfocado.</summary>
    private void OnViewportKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        System.Windows.Input.ICommand? command = (e.Key, ctrl, shift) switch
        {
            (Key.Z, true, false) => _vm.UndoCommand,
            (Key.Y, true, _) or (Key.Z, true, true) => _vm.RedoCommand,
            (Key.Delete, _, _) => _vm.DeleteSelectionCommand,
            (Key.C, true, _) => _vm.CopySelectionCommand,
            (Key.V, true, _) => _vm.PasteCommand,
            (Key.A, true, _) => _vm.SelectAllCommand,
            (Key.R, true, _) => _vm.ReplaceSelectionCommand,
            (Key.H, true, false) => _vm.HideSelectionCommand,
            (Key.H, true, true) => _vm.ShowAllBlocksCommand,
            (Key.Escape, _, _) => _vm.ClearBlockSelectionCommand,
            _ => null,
        };
        if (e.Key == Key.D && ctrl) { _vm.DuplicateCommand.Execute("X+"); e.Handled = true; return; }
        if (command is null) return;
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    private void OnDisplayMode(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && (sender as Control)?.Tag is string tag && int.TryParse(tag, out var mode)) _vm.DisplayModeIndex = mode;
    }

    private void OnHiddenChanged(IReadOnlyList<int> hidden) => Viewport.SetHiddenPaletteIndices(hidden);
    private void OnHighlightRequested(IReadOnlyCollection<Core.Model.Int3> blocks) => Viewport.SetHighlighted(blocks);

    // ---------- Vista ----------

    private void OnViewPreset(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string tag && Enum.TryParse<ViewPreset>(tag, out var preset))
            Viewport.SetView(preset);
    }

    private void OnFrame(object? sender, RoutedEventArgs e) => Viewport.FrameModel();
    private void OnResetCamera(object? sender, RoutedEventArgs e) => Viewport.ResetCamera();
    private void OnClearSelection(object? sender, RoutedEventArgs e) => Viewport.SelectBlock(null);

    private void OnToggleGrid(object? sender, RoutedEventArgs e) => SetGrid(!Viewport.ShowGrid);
    private void OnToggleAxes(object? sender, RoutedEventArgs e) => SetAxes(!Viewport.ShowAxes);
    private void OnToggleBounds(object? sender, RoutedEventArgs e) => SetBounds(!Viewport.ShowBounds);

    private void SetGrid(bool on)
    {
        Viewport.ShowGrid = on;
        MenuGrid.IsChecked = on; ToggleGrid.IsChecked = on;
        if (_vm is not null) _vm.Settings.ShowGrid = on;
    }

    private void SetAxes(bool on)
    {
        Viewport.ShowAxes = on;
        MenuAxes.IsChecked = on; ToggleAxes.IsChecked = on;
        if (_vm is not null) _vm.Settings.ShowAxes = on;
    }

    private void OnToggleTextures(object? sender, RoutedEventArgs e) => SetTextures(!Viewport.UseTextures);

    private void SetTextures(bool on)
    {
        Viewport.UseTextures = on;
        MenuTextures.IsChecked = on; ToggleTextures.IsChecked = on;
        if (_vm is not null) _vm.Settings.ShowTextures = on;
    }

    private void SetBounds(bool on)
    {
        Viewport.ShowBounds = on;
        MenuBounds.IsChecked = on; ToggleBounds.IsChecked = on;
        if (_vm is not null) _vm.Settings.ShowBounds = on;
    }

    /// <summary>Contrae o expande un panel conservando su tamaño anterior.</summary>
    private void OnTogglePanel(object? sender, RoutedEventArgs e)
    {
        switch ((sender as Control)?.Tag as string)
        {
            case "Left":
                if (LeftPanel.IsVisible) _leftWidth = MainGrid.ColumnDefinitions[0].Width;
                LeftPanel.IsVisible = !LeftPanel.IsVisible;
                MainGrid.ColumnDefinitions[0].Width = LeftPanel.IsVisible ? _leftWidth : new GridLength(0);
                MainGrid.ColumnDefinitions[1].Width = new GridLength(LeftPanel.IsVisible ? 4 : 0);
                MenuLeft.IsChecked = LeftPanel.IsVisible;
                break;
            case "Right":
                if (RightPanel.IsVisible) _rightWidth = MainGrid.ColumnDefinitions[4].Width;
                RightPanel.IsVisible = !RightPanel.IsVisible;
                MainGrid.ColumnDefinitions[4].Width = RightPanel.IsVisible ? _rightWidth : new GridLength(0);
                MainGrid.ColumnDefinitions[3].Width = new GridLength(RightPanel.IsVisible ? 4 : 0);
                MenuRight.IsChecked = RightPanel.IsVisible;
                break;
            case "Bottom":
                if (BottomPanel.IsVisible) _bottomHeight = RootGrid.RowDefinitions[2].Height;
                BottomPanel.IsVisible = !BottomPanel.IsVisible;
                RootGrid.RowDefinitions[2].Height = BottomPanel.IsVisible ? _bottomHeight : new GridLength(0);
                RootGrid.RowDefinitions[1].Height = new GridLength(BottomPanel.IsVisible ? 4 : 0);
                MenuBottom.IsChecked = BottomPanel.IsVisible;
                break;
        }
    }

    // ---------- Archivos ----------

    private void BuildRecentMenu()
    {
        if (_vm is null) return;
        var items = new List<object>();
        foreach (var recent in _vm.RecentFiles)
        {
            var item = new MenuItem { Header = recent.Name, Command = _vm.OpenRecentCommand, CommandParameter = recent };
            ToolTip.SetTip(item, recent.Path);
            items.Add(item);
        }
        if (items.Count == 0) items.Add(new MenuItem { Header = "(sin archivos recientes)", IsEnabled = false });
        RecentMenu.ItemsSource = items;
    }

    private void OnRecentDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (RecentList.SelectedItem is RecentFileItem item) _vm?.OpenRecentCommand.Execute(item);
    }

    private void OnExplorerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ExplorerList.SelectedItem is ExplorerItem item) _vm?.OpenExplorerItemCommand.Execute(item);
    }

#pragma warning disable CS0618 // API cl�sica de arrastrar y soltar (sigue soportada en Avalonia 11.3)
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var file = e.Data.GetFiles()?.FirstOrDefault()?.TryGetLocalPath();
        if (file is null || _vm is null) return;
        if (!SchematicImporter.IsSupportedExtension(file))
            _vm.Log(LogLevel.Warning, $"Extensión no reconocida: {Path.GetFileName(file)}. Se intentará detectar el formato por el contenido.");
        await _vm.LoadAsync(file);
    }

#pragma warning restore CS0618

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private async void OnShowControls(object? sender, RoutedEventArgs e) =>
        await ShowMessageAsync("Controles del visor",
            "Ratón\n" +
            "• Botón izquierdo + arrastrar: orbitar\n" +
            "• Botón derecho / central + arrastrar (o Mayús + izquierdo): desplazar\n" +
            "• Rueda: zoom\n" +
            "• Clic: seleccionar bloque\n\n" +
            "Teclado (con el visor enfocado)\n" +
            "• 1 / Ctrl+1: frontal / trasera\n" +
            "• 3 / Ctrl+3: lateral derecha / izquierda\n" +
            "• 7 / Ctrl+7: superior / inferior\n" +
            "• 5: isométrica · F: centrar · Esc: quitar selección\n\n" +
            "Editor (con el visor enfocado)\n" +
            "• Clic: seleccionar · Ctrl+clic: añadir/quitar · Mayús+clic: todos los del mismo tipo\n" +
            "• Alt+clic en dos bloques: seleccionar la región entre ellos (Ctrl+Alt para añadir)\n" +
            "• Ctrl+R: reemplazar por el pincel (pestaña Biblioteca) · Supr: borrar\n" +
            "• Ctrl+C / Ctrl+V: copiar / pegar junto a la cara en la que hiciste clic · Ctrl+D: duplicar al lado\n" +
            "• Ctrl+H: ocultar selección · Ctrl+Mayús+H: mostrar todo · Ctrl+A: seleccionar todo\n" +
            "• Ctrl+Z / Ctrl+Y: deshacer / rehacer");

    // ---------- IDialogService ----------

    public async Task<string?> PickSchematicFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir construcción de Minecraft",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Construcciones y proyectos") { Patterns = ["*.schem", "*.schematic", "*.litematic", "*.nbt", "*.ssproj"] },
                new FilePickerFileType("Sponge Schematic") { Patterns = ["*.schem"] },
                new FilePickerFileType("MCEdit Schematic") { Patterns = ["*.schematic"] },
                new FilePickerFileType("Litematica") { Patterns = ["*.litematic"] },
                new FilePickerFileType("Estructura de Minecraft") { Patterns = ["*.nbt"] },
                FilePickerFileTypes.All,
            ],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickFolderAsync()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Elegir carpeta de construcciones",
            AllowMultiple = false,
        });
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    /// <summary>Carpeta inicial de los diálogos de guardar: la del proyecto o archivo abierto, si existe.</summary>
    private static async Task<IStorageFolder?> StartFolderAsync(IStorageProvider provider, MainWindowViewModel? vm) =>
        vm?.DocumentFolder is { } folder ? await provider.TryGetFolderFromPathAsync(folder) : null;

    public async Task<string?> PickSaveFileAsync(string title, string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedStartLocation = await StartFolderAsync(StorageProvider, _vm),
            SuggestedFileName = suggestedName,
            DefaultExtension = Path.GetExtension(suggestedName).TrimStart('.'),
            FileTypeChoices = [FileType(Path.GetExtension(suggestedName))],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PickOpenFileAsync(string title, string extension = ".json")
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [FileType(extension), FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    private static FilePickerFileType FileType(string extension) => extension.ToLowerInvariant() switch
    {
        ".ssproj" => new FilePickerFileType("Proyecto de Schematic Studio") { Patterns = ["*.ssproj"] },
        ".json" => new FilePickerFileType("Reglas JSON") { Patterns = ["*.json"] },
        _ => new FilePickerFileType(extension.TrimStart('.').ToUpperInvariant()) { Patterns = ["*" + extension] },
    };

    /// <summary>Diálogo con varios botones; devuelve el índice pulsado (−1 si se cierra la ventana).</summary>
    public async Task<int> ChooseAsync(string title, string message, params string[] buttons)
    {
        int result = -1;
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children = { new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 13 }, row },
            },
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var b = new Button { Content = buttons[i], Padding = new Thickness(16, 4), IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => { result = index; dialog.Close(); };
            row.Children.Add(b);
        }
        await dialog.ShowDialog(this);
        return result;
    }

    /// <summary>Selector de bloque con buscador: devuelve el identificador elegido o null.</summary>
    public async Task<string?> PickBlockAsync(string title, string subtitle, IReadOnlyList<BlockChoice> choices)
    {
        string? result = null;
        var search = new TextBox { Watermark = "Buscar bloque (nombre o identificador)…", FontSize = 13 };
        var list = new ListBox
        {
            ItemsSource = choices,
            Background = Avalonia.Media.Brushes.Transparent,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<BlockChoice>((c, _) =>
            {
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,70,110") };
                var swatch = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(2), Background = c?.Swatch, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                var name = new StackPanel { Children = { new TextBlock { Text = c?.Pretty, FontSize = 12 }, new TextBlock { Text = c?.Name, FontSize = 10, Opacity = 0.6 } } };
                var score = new TextBlock { Text = c?.ScoreText, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                var detail = new TextBlock { Text = c?.Detail, FontSize = 11, Opacity = 0.6, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(name, 1); Grid.SetColumn(score, 2); Grid.SetColumn(detail, 3);
                g.Children.Add(swatch); g.Children.Add(name); g.Children.Add(score); g.Children.Add(detail);
                return g;
            }),
        };
        search.TextChanged += (_, _) =>
        {
            var q = search.Text?.Trim() ?? "";
            list.ItemsSource = q.Length == 0 ? choices
                : choices.Where(c => c.Pretty.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        };
        if (choices.Count > 0) list.SelectedIndex = 0;

        var ok = new Button { Content = "Usar este bloque", IsDefault = true, Padding = new Thickness(16, 4), Classes = { "accent" } };
        var cancel = new Button { Content = "Cancelar", IsCancel = true, Padding = new Thickness(16, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } };
        var header = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                search,
            },
        };
        var layout = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 10, 0, 0);
        header.Margin = new Thickness(0, 0, 0, 10);
        layout.Children.Add(header);
        layout.Children.Add(buttons);
        layout.Children.Add(list);

        var dialog = new Window
        {
            Title = title,
            Width = 640,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Content = layout,
        };
        void Accept()
        {
            if (list.SelectedItem is BlockChoice c) { result = c.Name; dialog.Close(); }
        }
        ok.Click += (_, _) => Accept();
        list.DoubleTapped += (_, _) => Accept();
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => search.Focus();
        await dialog.ShowDialog(this);
        return result;
    }

    /// <summary>
    /// Diálogo de exportación: formato, versión de Minecraft, opciones e informe de validación
    /// (se recalcula al cambiar cualquier opción). Solo escribe al pulsar «Exportar…».
    /// </summary>
    public async Task ShowExportDialogAsync(MainWindowViewModel vm)
    {
        var formats = SchematicStudio.FormatConverter.ExportFormatInfo.All;
        var formatBox = new ComboBox
        {
            ItemsSource = formats.Select(SchematicStudio.FormatConverter.ExportFormatInfo.DisplayName).ToList(),
            SelectedIndex = formats.ToList().IndexOf(vm.DefaultExportFormat()),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var versionBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var approx = new CheckBox { Content = "Bloques sin equivalencia: usar la opción más parecida (si no, se exportan como aire)", IsChecked = true };
        var includeAir = new CheckBox { Content = "Incluir el aire (como el bloque de estructuras; si no, esas posiciones no se modifican al colocarla)", IsChecked = true };
        var reviewed = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12, Opacity = 0.8 };
        var report = new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12 };
        var busy = new ProgressBar { IsIndeterminate = true, Height = 4, MinHeight = 4, IsVisible = false };
        var export = new Button { Content = "Exportar…", Padding = new Thickness(18, 5), Classes = { "accent" }, IsEnabled = false };
        var cancel = new Button { Content = "Cerrar", Padding = new Thickness(18, 5), IsCancel = true };

        SchematicStudio.FormatConverter.ExportPlan? plan = null;
        int planRequest = 0;
        SchematicStudio.FormatConverter.ExportFormat Format() => formats[Math.Max(0, formatBox.SelectedIndex)];

        void FillVersions()
        {
            var f = Format();
            var versions = vm.VersionsFor(f);
            versionBox.ItemsSource = versions;
            versionBox.SelectedItem = vm.DefaultExportVersion(f);
            includeAir.IsVisible = f == SchematicStudio.FormatConverter.ExportFormat.StructureNbt;
        }

        async Task Replan()
        {
            int id = ++planRequest;
            export.IsEnabled = false;
            if (versionBox.SelectedItem is not VersionDatabase.GameVersion target) { report.Text = "Elige una versión."; return; }
            reviewed.Text = vm.UsesReviewedConversion(target)
                ? $"Se usará tu conversión revisada a {target.Id} (con tus cambios manuales y reglas)."
                : vm.SourceVersion?.Id == target.Id
                    ? $"Misma versión que el original ({target.Id}): solo cambia el formato."
                    : $"Se convertirá automáticamente de {vm.SourceVersion?.Id} a {target.Id} con tus reglas y una similitud mínima del {vm.MinSimilarity:0} %. Para revisar cada sustitución, usa antes «Convertir».";
            busy.IsVisible = true;
            report.Text = "Comprobando…";
            var p = await vm.PlanExportAsync(Format(), target, includeAir.IsChecked == true, approx.IsChecked == true);
            if (id != planRequest) return; // hay una comprobación más reciente
            busy.IsVisible = false;
            plan = p;
            if (p is null) { report.Text = "No hay nada que exportar."; return; }
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(p.CanExport ? "✔ Se puede exportar." : "✘ No se puede exportar con estas opciones:");
            foreach (var e in p.Errors) sb.AppendLine("• " + e);
            sb.AppendLine($"Bloques: {p.TotalBlocks:N0} · dimensiones {p.Prepared.Width}×{p.Prepared.Height}×{p.Prepared.Length} · DataVersion {target.DataVersion}{(target.IsLegacy ? " (legacy)" : "")}");
            foreach (var i in p.Info) sb.AppendLine("• " + i);
            if (p.LostBlocks > 0) sb.AppendLine($"⚠ {p.LostBlocks:N0} bloques se exportarán como aire.");
            foreach (var w in p.Warnings) sb.AppendLine("⚠ " + w);
            sb.AppendLine("Tras escribirlo, el archivo se volverá a leer y se comparará bloque a bloque. El original no se modifica.");
            report.Text = sb.ToString();
            export.IsEnabled = p.CanExport;
        }

        formatBox.SelectionChanged += async (_, _) => { FillVersions(); await Replan(); };
        versionBox.SelectionChanged += async (_, _) => await Replan();
        approx.IsCheckedChanged += async (_, _) => await Replan();
        includeAir.IsCheckedChanged += async (_, _) => await Replan();

        Grid Row(string label, Control control)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*"), Margin = new Thickness(0, 3) };
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
            Grid.SetColumn(control, 1);
            g.Children.Add(l);
            g.Children.Add(control);
            return g;
        }

        var dialog = new Window
        {
            Title = "Exportar construcción",
            Width = 720,
            Height = 640,
            MinWidth = 560,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Children = { cancel, export } };
        var top = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "Exportar construcción", FontSize = 18, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = ".schematic usa IDs numéricos (1.12.2 o anterior); .schem, .litematic y .nbt usan nombres de bloque (1.13+). Si eliges otra versión, la construcción se convierte.", TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) },
                Row("Formato", formatBox),
                Row("Versión de Minecraft", versionBox),
                approx,
                includeAir,
                reviewed,
                busy,
            },
        };
        var layout = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(top);
        layout.Children.Add(buttons);
        layout.Children.Add(new Border
        {
            Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10), CornerRadius = new CornerRadius(4),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromRgb(0x23, 0x24, 0x28)),
            Child = new ScrollViewer { Content = report },
        });
        dialog.Content = layout;

        cancel.Click += (_, _) => dialog.Close();
        export.Click += async (_, _) =>
        {
            if (plan is not { CanExport: true } p || versionBox.SelectedItem is not VersionDatabase.GameVersion target) return;
            var ext = SchematicStudio.FormatConverter.ExportFormatInfo.Extension(Format());
            var file = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Guardar construcción exportada",
                SuggestedStartLocation = await StartFolderAsync(dialog.StorageProvider, vm),
                SuggestedFileName = vm.SuggestedExportName(Format(), target),
                DefaultExtension = ext.TrimStart('.'),
                FileTypeChoices = [new FilePickerFileType(SchematicStudio.FormatConverter.ExportFormatInfo.DisplayName(Format())) { Patterns = ["*" + ext] }],
            });
            var path = file?.TryGetLocalPath();
            if (path is null) return;
            export.IsEnabled = false;
            busy.IsVisible = true;
            var result = await vm.RunExportAsync(p, path);
            busy.IsVisible = false;
            if (result is null) { export.IsEnabled = true; return; }
            dialog.Close();
            await ShowMessageAsync(result.Verified ? "Exportación completada" : "Exportación con diferencias",
                $"{result.Path}\n{result.FileSize / 1024.0:N0} KB · Minecraft {target.Id} · {SchematicStudio.FormatConverter.ExportFormatInfo.DisplayName(Format())}\n\n" +
                string.Join("\n", result.VerificationNotes) +
                (result.BackupPath is null ? "" : $"\n\nYa existía un archivo con ese nombre: se guardó una copia en {result.BackupPath}"));
        };

        FillVersions();
        dialog.Opened += async (_, _) => await Replan();
        await dialog.ShowDialog(this);
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        var ok = new Button { Content = "Aceptar", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(16, 4), IsDefault = true };
        var dialog = new Window
        {
            Title = title,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new SelectableTextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 13 },
                    ok,
                },
            },
        };
        ok.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }
}
