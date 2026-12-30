using System.Threading.Tasks;
using DCFApixels.WhimShader;

// Pipeline compiles only this adapter in memory. The implementation runs on the Editor main thread.
public static class WhimShaderChecks
{
    public static object Graph() => WhimShaderValidation.Run();
    public static object CheckedGraph(string monitor) => WhimShaderValidation.RunChecked(monitor);
    public static object Geometry(string monitor) => WhimShaderApi.ValidateGeometry(monitor);
    public static Task<object> MasterStack(string monitor) => WhimShaderWindow.CheckMasterStack(monitor);
    public static object GeometryPrimitives(string monitor) => WhimShaderApi.ValidateGeometryPrimitives(monitor);
    public static object PassSwitch(string monitor) => WhimShaderValidation.CheckPassSwitch(monitor);
    public static object PassSwitchScene(string monitor) => WhimShaderURPValidation.PassSwitchScene(monitor);
    public static object CustomPasses(string monitor) => WhimShaderURPValidation.CustomPasses(monitor);
    public static Task<object> CustomPassUI(string monitor) => WhimShaderWindow.CheckCustomPassUI(monitor);
    public static Task<object> ShaderSettings(string monitor) => WhimShaderWindow.CheckShaderSettings(monitor);
    public static Task<object> Panels(string monitor) => WhimShaderWindow.CheckPanels(monitor);
    public static Task<object> ImportUI(string monitor) => WhimShaderExpansionValidation.CheckImportUI(monitor);
    public static Task<object> BranchChoices(string monitor) => WhimShaderWindow.CheckBranchChoices(monitor);
    public static object Outline(string monitor) => WhimShaderURPValidation.Outline(monitor);
    public static Task<object> PassBranches(string monitor) => WhimShaderWindow.CheckPassBranches(monitor);
    public static Task<object> PassAuto(string monitor) => WhimShaderWindow.CheckPassAuto(monitor);
    public static object GraphImport(string monitor) => WhimShaderWindow.CheckGraphImport(monitor);
    public static Task<object> Fullscreen(string monitor) => WhimShaderWindow.CheckFullscreen(monitor);
    public static Task<object> PassPreview(string monitor) => WhimShaderWindow.CheckPassPreview(monitor);
    public static object Expansion(string monitor) => WhimShaderExpansionValidation.Run(monitor);
    public static object LitImport(string monitor) => WhimShaderExpansionValidation.CheckLitImport(monitor);
    public static object KeywordImport(string monitor) => WhimShaderExpansionValidation.CheckKeywordImport(monitor);
    public static Task<object> Reroute(string monitor) => WhimShaderWindow.CheckReroute(monitor);
    public static Task<object> Wires(string monitor) => WhimShaderWindow.CheckWires(monitor);
    public static Task<object> Scheduler(string monitor) => WhimShaderWindow.CheckScheduler(monitor);
    public static Task<object> NodeSettings(string monitor) => WhimShaderWindow.CheckNodeSettings(monitor);
    public static Task<object> StageSettings(string monitor) => WhimShaderWindow.CheckStageSettings(monitor);
    public static Task<object> NodeOptions(string monitor) => WhimShaderWindow.CheckNodeOptions(monitor);
    public static Task<object> Colors(string monitor) => WhimShaderWindow.CheckColors(monitor);
    public static object Lighting(string monitor) => WhimShaderValidation.CheckLighting(monitor);
    public static object URP() => WhimShaderURPValidation.Run();
    public static Task<object> Reliability() => WhimShaderReliabilityValidation.Run();
    public static Task<object> CreateMenu() => WhimShaderPerformance.CheckCreateMenu();
    public static Task<object> Structure(int nodes, int repeats) => WhimShaderPerformance.RunStructure(nodes, repeats);
    // The local flag is shared with Invoke-GuardedCheck.ps1. Both modes require a live monitor.
    static bool MonitorOnly => System.IO.File.Exists("UserSettings/WhimShader.MemoryMonitorOnly");
    public static Task<object> Light(string monitor, int ramMiB, int commitMiB, int gpuMiB, string resume = "", bool compareReconnect = false)
    {
        if (!MonitorOnly && (ramMiB < 3072 || commitMiB < 3072 || gpuMiB < 1536))
            throw new System.InvalidOperationException("Light cancelled. Low memory sample.");
        return WhimShaderPerformance.RunLight(monitor, resume, compareReconnect);
    }
    public static Task<object> History(int nodes, string monitor, int ramMiB, int commitMiB, int gpuMiB, string resume = "")
    {
        if (!MonitorOnly && (ramMiB < 5120 || commitMiB < 6144 || gpuMiB < 3072))
            throw new System.InvalidOperationException("History cancelled. Low memory sample.");
        return WhimShaderPerformance.RunHistory(nodes, monitor, resume);
    }
    public static Task<object> Workspace(int nodes, int repeats) => WhimShaderPerformance.RunWorkspace(nodes, repeats);
    public static Task<object> Benchmark() => WhimShaderPerformance.Run();
    public static Task<object> Editing() => WhimShaderPerformance.CheckEditing();
    public static Task<object> Interaction() => WhimShaderPerformance.CheckInteractions();
    public static Task<object> Connections() => WhimShaderPerformance.CheckConnections();
    public static Task<object> Burst(int repeats, int branches) => WhimShaderPerformance.RunBurst(repeats, branches);
    public static Task<object> Scheduling() => WhimShaderPerformance.CheckScheduling();
    public static Task<object> RenderPaths() => WhimShaderPerformance.CheckRenderPaths();
    public static Task<object> Animation() => WhimShaderPerformance.RunAnimation();
    public static Task<object> Uniforms() => WhimShaderPerformance.CheckUniforms();
    public static Task<object> WorkloadBenchmark(int repeats, int nodes, int branches, int chain) =>
        WhimShaderPerformance.RunPanel(repeats, nodes, branches, chain);
    public static Task<object> PanelBenchmark(int repeats, int nodes) =>
        WhimShaderPerformance.RunPanel(repeats, nodes);
    public static Task<object> CustomBenchmark(int repeats, int branches, int seed) =>
        WhimShaderPerformance.Run(repeats, branches, seed);
}
