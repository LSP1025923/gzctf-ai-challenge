using GZCTF.Integration.Test.Base;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GZCTF.Integration.Test.Tests.Utils;

[Collection(nameof(IntegrationTestCollection))]
public class PrelaunchHelperTests(GZCTFApplicationFactory factory)
{
    [Fact]
    public async Task ActiveDirectChallengeContainers_AreDetectedWithoutFlaggingExcludedContainers()
    {
        var suffix = TestDataSeeder.RandomName(8);
        var user = await TestDataSeeder.CreateUserAsync(factory.Services, $"prelaunch{suffix}", "Test1234!");
        var team = await TestDataSeeder.CreateTeamAsync(factory.Services, user.Id, $"prelaunch-team-{suffix}");
        var game = await TestDataSeeder.CreateGameAsync(factory.Services, $"prelaunch-game-{suffix}");
        var challenge = await TestDataSeeder.CreateStaticChallengeAsync(
            factory.Services, game.Id, $"prelaunch-challenge-{suffix}", $"flag{{{suffix}}}");
        var participation = await TestDataSeeder.JoinGameAsync(
            factory.Services, game.Id, team.Id, user.Id);

        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var instance = await context.GameInstances.SingleAsync(i =>
            i.ParticipationId == participation.Id && i.ChallengeId == challenge.Id);
        await using var transaction = await context.Database.BeginTransactionAsync();
        var preview = CreateContainer($"preview-{suffix}", isProxy: false);
        var challengeContainer = CreateContainer($"challenge-{suffix}", isProxy: false);

        context.Containers.AddRange(preview, challengeContainer);
        await context.SaveChangesAsync();
        Assert.False(await HasActiveDirectChallengeContainersAsync(context));

        instance.ContainerId = challengeContainer.Id;
        await context.SaveChangesAsync();
        Assert.True(await HasActiveDirectChallengeContainersAsync(context));

        challengeContainer.Status = ContainerStatus.Destroyed;
        await context.SaveChangesAsync();
        Assert.False(await HasActiveDirectChallengeContainersAsync(context));

        challengeContainer.Status = ContainerStatus.Running;
        challengeContainer.IsProxy = true;
        await context.SaveChangesAsync();
        Assert.False(await HasActiveDirectChallengeContainersAsync(context));
    }

    private static Task<bool> HasActiveDirectChallengeContainersAsync(AppDbContext context)
    {
        var method = typeof(PrelaunchHelper).GetMethod(
            "HasActiveDirectChallengeContainersAsync",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        return Assert.IsAssignableFrom<Task<bool>>(method.Invoke(null, [context, CancellationToken.None]));
    }

    private static Container CreateContainer(string runtimeId, bool isProxy) => new()
    {
        Id = Guid.NewGuid(),
        Image = "challenge:test",
        ContainerId = runtimeId,
        Status = ContainerStatus.Running,
        IsProxy = isProxy,
        IP = "127.0.0.1",
        Port = 8080,
        StartedAt = DateTimeOffset.UtcNow,
        ExpectStopAt = DateTimeOffset.UtcNow.AddHours(1)
    };
}
