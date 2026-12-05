using System.Text.Json.Serialization;
using ChatGPTDesktopManager.Application.Updates;

namespace ChatGPTDesktopManager.Windows.Packages;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(UserUpdatePreferences))]
internal sealed partial class UpdatePreferencesJson : JsonSerializerContext;
