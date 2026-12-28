namespace SfModCheck;

/// <summary>Lets Mutagen find a translated plugin's texts on Linux. With any archive beside the plugin, Mutagen 0.55.0 asks
/// where the game's Plugins.txt is before it reads a text. It takes that from the variable LocalAppData (this spelling),
/// which only Windows sets, or from Steam's Proton folder, and without either it throws for every name and text. The file
/// itself doesn't have to exist.</summary>
static class TextsOnLinux
{
    const string Variable = "LocalAppData";

    /// <summary>Sets the variable for this program, when nobody has, to the folder .NET takes for it on Linux
    /// (~/.local/share).</summary>
    public static void Prepare()
    {
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable(Variable) != null) return;
        Environment.SetEnvironmentVariable(Variable,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));
    }
}
