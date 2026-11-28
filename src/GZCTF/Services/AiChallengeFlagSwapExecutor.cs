using System.Text;
using Docker.DotNet;
using Docker.DotNet.Models;
using GZCTF.Services.Container.Provider;

namespace GZCTF.Services;

/// <summary>
/// Docker-mode only helper that overwrites /flag inside a running challenge
/// container with the marked canary variant. The swap is best-effort: a failed
/// exec never changes flag verification and only logs a warning.
/// </summary>
public sealed class AiChallengeFlagSwapExecutor(
    IContainerProvider<DockerClient, DockerMetadata> provider,
    ILogger<AiChallengeFlagSwapExecutor> logger)
{
    private const string SwapScript = "cat > /flag && chmod 644 /flag 2>/dev/null || true";

    public async Task<bool> TrySwapFlagAsync(string containerId, string flagContent,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(containerId) || string.IsNullOrWhiteSpace(flagContent))
            return false;

        try
        {
            var client = provider.GetProvider();
            var create = new ContainerExecCreateParameters
            {
                AttachStdin = true,
                AttachStdout = true,
                AttachStderr = true,
                Cmd = ["sh", "-c", SwapScript]
            };

            var execId = (await client.Exec.CreateContainerExecAsync(containerId, create, token)).ID;
            using var stream =
                await client.Exec.StartContainerExecAsync(execId, new ContainerExecStartParameters(), token);

            var payload = Encoding.UTF8.GetBytes(flagContent + "\n");
            await stream.WriteAsync(payload, 0, payload.Length, token);
            stream.CloseWrite();
            await stream.ReadOutputToEndAsync(token);

            var inspect = await client.Exec.InspectContainerExecAsync(execId, token);
            if (inspect.ExitCode == 0)
            {
                logger.LogDebug("Canary flag swapped in container {ContainerId}", containerId);
                return true;
            }

            logger.LogWarning("Canary flag swap for container {ContainerId} exited with {ExitCode}",
                containerId, inspect.ExitCode);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to swap canary flag in container {ContainerId}", containerId);
            return false;
        }
    }
}
