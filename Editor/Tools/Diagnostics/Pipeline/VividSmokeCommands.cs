using Unity.Pipeline.Commands;

namespace VividRP.Editor
{
    public static class VividSmokeCommands
    {
        [CliCommand(
            "vivid_smoke",
            "Run lightweight non-destructive VividRP Editor smoke checks (rendergraphs, editors, resources, subsystems, or all); returns JSON.",
            MainThreadRequired = true,
            Tags = new[] { "vividrp/smoke", "vividrp/diagnostics" })]
        public static string Execute(
            [CliArg("request", "Action name or JSON {\"action\":\"all|rendergraphs|editors|resources|subsystems\"}.")]
            string request = "all")
            => VividSmokeChecks.Execute(request);
    }
}
