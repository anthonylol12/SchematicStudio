using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SchematicStudio.UI.Services;
using SchematicStudio.UI.ViewModels;
using SchematicStudio.UI.Views;

namespace SchematicStudio.UI;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var settings = SettingsService.Load();
            var vm = new MainWindowViewModel(settings);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            desktop.ShutdownRequested += (_, _) => vm.SaveSettings();
            desktop.Exit += (_, _) => vm.EndRecoverySession();
            vm.StartRecoverySession();

            _ = StartupAsync(vm, desktop.Args ?? []);
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Arranque: abre el archivo indicado mientras se carga la base de datos de bloques en segundo plano.
    /// Opciones: <c>SchematicStudio.exe archivo [--to versión] [--view original|convertido|comparacion]</c>.
    /// </summary>
    private static async Task StartupAsync(MainWindowViewModel vm, string[] args)
    {
        string? Option(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var file = args.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a));

        var dbTask = vm.InitializeDatabaseAsync();
        if (file is not null) await vm.LoadAsync(file);
        await dbTask;
        if (vm.HasRecovery && file is null) await vm.RecoverAsync();

        if (Option("--to") is { } target && vm.Database?.Find(target) is { } version && vm.CurrentSchematic is not null)
        {
            vm.TargetVersion = version;
            await vm.ConvertCommand.ExecuteAsync(null);
            vm.DisplayModeIndex = Option("--view") switch
            {
                "original" => 0,
                "comparacion" or "comparison" => 2,
                _ => 1,
            };
        }

        if (Option("--save-project") is { } projectPath && vm.CurrentSchematic is not null) await vm.SaveProjectToAsync(projectPath);

        // Exportación directa: --export ruta [--format schem|schem2|schematic|litematic|nbt] [--to versión]
        if (Option("--export") is { } exportPath && vm.CurrentSchematic is not null && vm.Database is { } db)
        {
            var format = (Option("--format") ?? Path.GetExtension(exportPath).TrimStart('.')).ToLowerInvariant() switch
            {
                "schem2" => FormatConverter.ExportFormat.SpongeV2,
                "schematic" => FormatConverter.ExportFormat.McEdit,
                "litematic" => FormatConverter.ExportFormat.Litematica,
                "nbt" => FormatConverter.ExportFormat.StructureNbt,
                _ => FormatConverter.ExportFormat.SpongeV3,
            };
            var exportVersion = Option("--to") is { } v ? db.Find(v) : vm.DefaultExportVersion(format);
            if (exportVersion is null) { vm.Log(LogLevel.Error, "Versión de exportación desconocida."); return; }
            var plan = await vm.PlanExportAsync(format, exportVersion, includeAir: true, approximate: true);
            if (plan is { CanExport: true }) await vm.RunExportAsync(plan, exportPath);
            else vm.Log(LogLevel.Error, "No se puede exportar: " + string.Join(" ", plan?.Errors ?? []));
        }
    }
}
