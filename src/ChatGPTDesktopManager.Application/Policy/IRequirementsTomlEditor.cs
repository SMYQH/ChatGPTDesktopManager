namespace ChatGPTDesktopManager.Application.Policy;

public interface IRequirementsTomlEditor
{
    bool? GetInAppUpdates(string document);
    string SetInAppUpdates(string document, bool? value);
}
