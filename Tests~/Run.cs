using System.Threading.Tasks;
using DCFApixels.WhimShader;

// Pipeline compiles only this adapter in memory. The implementation runs on the Editor main thread.
public static class WhimShaderChecks
{
    public static Task<object> Reliability() => WhimShaderReliabilityValidation.Run();
    public static Task<object> Benchmark() => WhimShaderPerformance.Run();
    public static Task<object> Connections() => WhimShaderPerformance.CheckConnections();
    public static Task<object> CustomBenchmark(int repeats, int branches, int seed) =>
        WhimShaderPerformance.Run(repeats, branches, seed);
}
