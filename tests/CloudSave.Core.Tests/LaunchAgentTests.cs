using System.Xml.Linq;
using CloudSave.Worker;

namespace CloudSave.Core.Tests;

public sealed class LaunchAgentTests
{
    private static XElement Dict(string plist) => XDocument.Parse(plist).Root!.Element("dict")!;

    /// <summary>El valor que sigue a una &lt;key&gt; del diccionario.</summary>
    private static XElement? Value(XElement dict, string key) =>
        dict.Elements("key").FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().First();

    [Fact]
    public void Builds_a_valid_plist_with_program_arguments_and_dotnet_root()
    {
        var plist = LaunchAgent.Build("/Applications/CloudSave.app/Contents/MacOS/CloudSave", ["--worker"],
            "/usr/local/share/dotnet", "/Users/yo/Library/Logs/CloudSave/worker.log");
        var dict = Dict(plist);

        Assert.Equal(LaunchAgent.Label, Value(dict, "Label")!.Value);
        Assert.Equal(["/Applications/CloudSave.app/Contents/MacOS/CloudSave", "--worker"],
            Value(dict, "ProgramArguments")!.Elements("string").Select(e => e.Value));
        var env = Value(dict, "EnvironmentVariables")!;
        Assert.Equal("/usr/local/share/dotnet", Value(env, "DOTNET_ROOT")!.Value);
        Assert.Equal("true", Value(dict, "RunAtLoad")!.Name.LocalName);
        Assert.Equal("/Users/yo/Library/Logs/CloudSave/worker.log", Value(dict, "StandardErrorPath")!.Value);
    }

    [Fact]
    public void Escapes_xml_characters_and_omits_optional_keys()
    {
        var file = "/Users/a&b/<Juegos> \"CloudSave\"/CloudSave";
        var plist = LaunchAgent.Build(file, ["--worker", "x'y"], dotnetRoot: null);
        var dict = Dict(plist); // sin escapar no sería XML válido

        Assert.Equal([file, "--worker", "x'y"], Value(dict, "ProgramArguments")!.Elements("string").Select(e => e.Value));
        Assert.Null(Value(dict, "EnvironmentVariables"));
        Assert.Null(Value(dict, "StandardErrorPath"));
    }
}
