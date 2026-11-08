using CommunityToolkit.Mvvm.Input;
using SchematicStudio.ConversionEngine;
using SchematicStudio.FormatConverter;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.UI.ViewModels;

/// <summary>Exportación a .schem / .schematic / .litematic / .nbt en cualquier versión.</summary>
public sealed partial class MainWindowViewModel
{
    public bool CanExport => CurrentSchematic is not null && IsDatabaseReady;

    [RelayCommand]
    private async Task ExportAsync()
    {
        if (!CanExport || Dialogs is null) return;
        await Dialogs.ShowExportDialogAsync(this);
    }

    /// <summary>Versiones compatibles con un formato (las más recientes primero).</summary>
    public IReadOnlyList<GameVersion> VersionsFor(ExportFormat format) =>
        GameVersions.Where(v => ExportFormatInfo.IsCompatible(format, v)).ToList();

    /// <summary>Versión propuesta: la de la conversión revisada, la de origen o la más adecuada al formato.</summary>
    public GameVersion? DefaultExportVersion(ExportFormat format)
    {
        var options = VersionsFor(format);
        if (_conversion is not null && options.Contains(_conversion.Target)) return _conversion.Target;
        if (SourceVersion is { } src && options.Contains(src)) return src;
        if (ExportFormatInfo.RequiresLegacy(format)) return options.FirstOrDefault(v => v.Id == "1.12.2") ?? options.FirstOrDefault();
        return options.FirstOrDefault(v => !v.Id.Contains("snapshot", StringComparison.OrdinalIgnoreCase) && !v.Id.Contains("-pre") && !v.Id.Contains("-rc"))
               ?? options.FirstOrDefault();
    }

    /// <summary>Formato propuesto según el archivo de origen.</summary>
    public ExportFormat DefaultExportFormat() => CurrentSchematic?.SourceFormat switch
    {
        Core.Model.SchematicFormat.McEdit => ExportFormat.SpongeV3,
        Core.Model.SchematicFormat.Litematica => ExportFormat.SpongeV3,
        Core.Model.SchematicFormat.StructureNbt => ExportFormat.SpongeV3,
        _ => ExportFormat.Litematica,
    };

    public bool UsesReviewedConversion(GameVersion target) => _conversion is not null && _conversion.Target.Id == target.Id;

    public string SuggestedExportName(ExportFormat format, GameVersion target)
    {
        var name = Path.GetFileNameWithoutExtension(CurrentSchematic?.SourcePath) ?? CurrentSchematic?.Name ?? "construccion";
        return ExportFormatInfo.SuggestedFileName(name, target.Id, format);
    }

    /// <summary>Prepara y valida la exportación (en segundo plano). No escribe nada.</summary>
    public Task<ExportPlan?> PlanExportAsync(ExportFormat format, GameVersion target, bool includeAir, bool approximate)
    {
        if (_db is not { } db || CurrentSchematic is not { } s) return Task.FromResult<ExportPlan?>(null);
        var source = SourceVersion ?? db.ForDataVersion(s.DataVersion) ?? target;
        var request = new ExportRequest
        {
            Source = s,
            SourceVersion = source,
            TargetVersion = target,
            Format = format,
            ReviewedConversion = _conversion,
            ConversionOptions = new ConversionOptions { MinSimilarity = MinSimilarity / 100.0, Rules = _rules },
            IncludeAir = includeAir,
            ApproximateUnmatched = approximate,
        };
        return Task.Run<ExportPlan?>(() => SchematicExporter.Plan(request, db));
    }

    /// <summary>Escribe, verifica y registra el resultado.</summary>
    public async Task<ExportResult?> RunExportAsync(ExportPlan plan, string path)
    {
        try
        {
            StatusText = $"Exportando {Path.GetFileName(path)}…";
            var result = await Task.Run(() => SchematicExporter.Export(plan, path));
            foreach (var w in plan.Warnings) Log(LogLevel.Warning, $"Exportación: {w}");
            Log(result.Verified ? LogLevel.Info : LogLevel.Error,
                $"Exportado {result.Path} ({ExportFormatInfo.DisplayName(plan.Request.Format)}, Minecraft {plan.Request.TargetVersion.Id}, {result.FileSize / 1024.0:N0} KB). " +
                (result.Verified ? "Verificación correcta." : $"La verificación encontró {result.Mismatches:N0} diferencias."));
            if (result.Verified) Log(LogLevel.Info, ExportFormatInfo.LoadInstructions(plan.Request.Format, result.Path));
            if (result.BackupPath is not null) Log(LogLevel.Info, $"El archivo existente se guardó como copia de seguridad: {result.BackupPath}");
            StatusText = result.Verified ? $"Exportado y verificado: {Path.GetFileName(result.Path)}" : "Exportado con diferencias: revisa el registro.";
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Core.Nbt.NbtFormatException)
        {
            Log(LogLevel.Error, $"No se pudo exportar: {ex.Message}");
            StatusText = "Error al exportar. Consulta la pestaña Errores.";
            if (Dialogs is not null) await Dialogs.ShowMessageAsync("Error al exportar", ex.Message);
            return null;
        }
    }
}

