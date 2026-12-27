using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record ComposerServiceTier(string Id, string Label, string Description);
public sealed record ComposerModel(string Id, string Label, string Description, string[] Efforts, string DefaultEffort,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComposerServiceTier[]? ServiceTiers = null);
public sealed record ComposerPlugin(string Id, string Label, string Description);
public sealed record ComposerCatalog(ComposerModel[] Models, ComposerPlugin[] Plugins, bool PluginsAvailable, string? PluginsUnavailableReason);
public sealed record ComposerPermissions(bool Known, string? Current, string[] Available, bool CanSelect, string? UnavailableReason);
public sealed record ComposerMode(string Id, string Label);
public sealed record ComposerSpeed(bool Known, string? SelectedTier)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DesktopWritable { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastKnownTier { get; init; }
}
public sealed record ComposerLastSavedDesktopSettings(string? Model, string? Effort);
public sealed record ComposerFileUpload(string Protocol, int ChunkBytes, long? MaxFileBytes, int MaxAttachments);
public sealed record ComposerOptions(ComposerModel[] Models, ComposerPlugin[] Plugins, bool PluginsAvailable, string? PluginsUnavailableReason,
    ComposerSpeed Speed, ComposerPermissions Permissions, ComposerMode[] Modes, string? SelectedModel, string? SelectedEffort,
    string SelectedMode, bool CanSend, bool CanStop, string? UnavailableReason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComposerFileUpload? FileUpload = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool QueueOnly { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanAttemptDesktopHandoff { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ComposerLastSavedDesktopSettings? LastSavedDesktopSettings { get; init; }
}
public sealed record ComposerPredictionSettings(string Model, string Effort);
public sealed record ComposerPrediction(string TurnId, string? Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ComposerPredictionSettings? Settings = null);
public sealed record ComposerSelection(string Model, string? Effort, string? Tier)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Known { get; init; }
}
public sealed record ComposerSpeedChange(string OperationId, string Model, string? Effort, string? Tier, ComposerSelection Expected);
public sealed record ConnectedSession(bool Connected);
public sealed record MessageRequest(string OperationId, string Text, string? Model, string? Effort, string[] PluginIds, string[] AttachmentIds,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Delivery = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Permission = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PredictionTurnId = null);
