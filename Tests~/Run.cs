using System.Threading.Tasks;
using DCFApixels.WhimShader;

// Pipeline compiles only this adapter in memory. The implementation runs on the Editor main thread.
public static class WhimShaderChecks
{
    public static object Graph() => WhimShaderValidation.Run();
    public static object URP() => WhimShaderURPValidation.Run();
    public static Task<object> Reliability() => WhimShaderReliabilityValidation.Run();
    public static Task<object> CreateMenu() => WhimShaderPerformance.CheckCreateMenu();
    public static Task<object> Structure(int nodes, int repeats) => WhimShaderPerformance.RunStructure(nodes, repeats);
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
