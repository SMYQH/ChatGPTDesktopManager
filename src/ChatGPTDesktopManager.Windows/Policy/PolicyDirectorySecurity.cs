using System.Security.AccessControl;
using System.Security.Principal;

namespace ChatGPTDesktopManager.Windows.Policy;

internal static class PolicyDirectorySecurity
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Installer = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private const FileSystemRights WriteRights = FileSystemRights.Write | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    internal static void EnsureDirectory(string path, bool userRead)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            var permissions = new DirectorySecurity();
            permissions.SetOwner(Administrators);
            permissions.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            permissions.AddAccessRule(Rule(Administrators, FileSystemRights.FullControl));
            permissions.AddAccessRule(Rule(System, FileSystemRights.FullControl));
            if (userRead)
                permissions.AddAccessRule(Rule(Users, FileSystemRights.ReadAndExecute));
            directory.Create(permissions);
        }

        EnsureAttributes(path);
        Verify(directory.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access), userRead);
    }

    internal static void VerifyFile(string path, bool userRead)
    {
        try
        {
            EnsureAttributes(path);
            Verify(new FileInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access), userRead);
        }
        catch (FileNotFoundException)
        {
            // A new file inherits the secured directory's permissions.
        }
    }

    private static void EnsureAttributes(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("A policy path is a reparse point.");
    }

    private static void Verify(FileSystemSecurity permissions, bool userRead)
    {
        var owner = (SecurityIdentifier?)permissions.GetOwner(typeof(SecurityIdentifier));
        if (owner is null || !IsTrusted(owner))
            throw new UnauthorizedAccessException("The policy path owner is not trusted.");

        foreach (FileSystemAccessRule rule in permissions.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || IsTrusted((SecurityIdentifier)rule.IdentityReference))
                continue;
            if (!userRead || (rule.FileSystemRights & WriteRights) != 0)
                throw new UnauthorizedAccessException("The policy path permissions are not safe.");
        }
    }

    private static bool IsTrusted(SecurityIdentifier identity) =>
        identity == Administrators || identity == System || identity == Installer;

    private static FileSystemAccessRule Rule(SecurityIdentifier principal, FileSystemRights rights) =>
        new(principal, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);
}
