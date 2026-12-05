using System.Text.Json.Serialization;
using ChatGPTDesktopManager.Core.Appearance;

namespace ChatGPTDesktopManager.Windows.Appearance;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, MaxDepth = 8,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ThemeManifest))]
internal sealed partial class ThemeManifestJson : JsonSerializerContext;
