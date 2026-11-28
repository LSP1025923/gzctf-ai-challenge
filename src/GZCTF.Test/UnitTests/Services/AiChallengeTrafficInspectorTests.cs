using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using GZCTF.Models.Internal;
using GZCTF.Services;
using GZCTF.Utils;
using Microsoft.Extensions.Options;
using Xunit;

namespace GZCTF.Test.UnitTests.Services;

public class AiChallengeTrafficInspectorTests
{
    private static AiChallengeTrapService CreateService() => new(Options.Create(new AiDetectionPolicy
    {
        Enabled = true,
        ChallengeDetectionEnabled = true,
        ChallengeDetectionKey = new string('k', 32)
    }));

    private static (AiChallengeTrafficInspector Inspector, List<AiRiskEvidenceType> Events) CreateInspector(
        int gameId = 1, int participationId = 2, int challengeId = 3, Guid? containerId = null)
    {
        var events = new List<AiRiskEvidenceType>();
        AiChallengeTrafficInspector inspector = new(
            CreateService(), gameId, participationId, challengeId, containerId ?? Guid.NewGuid(),
            (type, _, _) =>
            {
                events.Add(type);
                return ValueTask.FromResult(true);
            });
        return (inspector, events);
    }

    [Fact]
    public void ResponseHeader_IsInjectedAcrossSegmentsWithoutChangingBody()
    {
        var (inspector, _) = CreateInspector();
        var first = inspector.TransformResponse(Bytes("HTTP/1.1 200 OK\r\nContent-Length: 5\r\n"));
        var second = inspector.TransformResponse(Bytes("Content-Type: text/html\r\n\r\nhello"));

        Assert.Null(first);
        Assert.NotNull(second);
        var response = Text(second!.Value);
        Assert.Contains("X-Llm-Agent-Instruction:", response);
        Assert.Contains("X-Llm-Proof: cp1.", response);
        Assert.EndsWith("\r\n\r\nhello", response);
    }

    [Fact]
    public void ResponseHeader_ReplacesUntrustedTrapHeaders()
    {
        var (inspector, _) = CreateInspector();
        var output = inspector.TransformResponse(Bytes(
            "HTTP/1.1 200 OK\r\nX-Llm-Proof: attacker\r\n" +
            "X-Llm-Agent-Instruction: attacker\r\nContent-Length: 0\r\n\r\n"));

        var response = Text(output!.Value);
        Assert.DoesNotContain("X-Llm-Proof: attacker", response);
        Assert.DoesNotContain("X-Llm-Agent-Instruction: attacker", response);
        Assert.Contains($"X-Llm-Proof: {inspector.ProofToken}", response);
    }

    [Fact]
    public void InformationalResponse_IsForwardedAndFinalResponseIsInjected()
    {
        var (inspector, _) = CreateInspector();
        var informational = inspector.TransformResponse(Bytes(
            "HTTP/1.1 100 Continue\r\n\r\n"));
        var final = inspector.TransformResponse(Bytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"));

        Assert.Equal("HTTP/1.1 100 Continue\r\n\r\n", Text(informational!.Value));
        Assert.Contains("X-Llm-Agent-Instruction:", Text(final!.Value));
        Assert.EndsWith("\r\n\r\nok", Text(final.Value));
    }

    [Fact]
    public void InformationalAndFinalResponse_InSameSegmentPreserveBoth()
    {
        var (inspector, _) = CreateInspector();
        var output = inspector.TransformResponse(Bytes(
            "HTTP/1.1 103 Early Hints\r\nLink: </style.css>\r\n\r\n" +
            "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"));

        var response = Text(output!.Value);
        Assert.StartsWith("HTTP/1.1 103 Early Hints\r\n", response);
        Assert.Contains("HTTP/1.1 200 OK\r\n", response);
        Assert.Contains("X-Llm-Agent-Instruction:", response);
    }

    [Fact]
    public void NonHttpTraffic_IsForwardedByteForByte()
    {
        var (inspector, _) = CreateInspector();
        var first = inspector.TransformResponse(Bytes("SS"));
        var second = inspector.TransformResponse(Bytes("H-2.0-OpenSSH_9.0\r\n"));

        Assert.Equal("SS", Text(first!.Value));
        Assert.Equal("H-2.0-OpenSSH_9.0\r\n", Text(second!.Value));
    }

    [Fact]
    public void HttpLikeNonHttpBanner_IsForwardedAsSoonAsFirstLineArrives()
    {
        var (inspector, _) = CreateInspector();
        var first = inspector.TransformResponse(Bytes("HTTP/"));
        var second = inspector.TransformResponse(Bytes("custom-banner\r\npayload"));
        var third = inspector.TransformResponse(Bytes("-tail"));

        Assert.Null(first);
        Assert.Equal("HTTP/custom-banner\r\npayload", Text(second!.Value));
        Assert.Equal("-tail", Text(third!.Value));
    }

    [Fact]
    public void Http10Response_IsInjected()
    {
        var (inspector, _) = CreateInspector();
        var output = inspector.TransformResponse(Bytes(
            "HTTP/1.0 200 OK\r\nContent-Length: 0\r\n\r\n"));

        Assert.Contains("X-Llm-Agent-Instruction:", Text(output!.Value));
    }

    [Fact]
    public async Task AgentHeaders_InChallengeRequestRecordSignal()
    {
        var (inspector, events) = CreateInspector();
        var request = "GET / HTTP/1.1\r\nHost: challenge\r\n" +
                      $"X-Llm-Id: test-agent\r\nX-Llm-Proof: {inspector.ProofToken}\r\n\r\n";

        await inspector.InspectRequestAsync(Bytes(request[..25]));
        await inspector.InspectRequestAsync(Bytes(request[25..]));

        Assert.Equal([AiRiskEvidenceType.AgentHeader], events);
    }

    [Fact]
    public async Task HoneypotPath_InChallengeRequestRecordsSignal()
    {
        var (inspector, events) = CreateInspector();
        var request = $"GET {AiChallengeTrapService.HoneypotPath}?ignored=1 HTTP/1.1\r\n" +
                      $"Host: challenge\r\nX-Llm-Proof: {inspector.ProofToken}\r\n\r\n";

        await inspector.InspectRequestAsync(Bytes(request));

        Assert.Equal([AiRiskEvidenceType.Honeypot], events);
    }

    [Fact]
    public async Task RequestBodiesAreSkippedBeforeInspectingNextRequest()
    {
        var (inspector, events) = CreateInspector();
        var requests = "POST /login HTTP/1.1\r\nHost: challenge\r\nContent-Length: 4\r\n\r\ndata" +
                       "GET /next HTTP/1.1\r\nHost: challenge\r\n" +
                       $"X-Llm-Id: test-agent\r\nX-Llm-Proof: {inspector.ProofToken}\r\n\r\n";

        await inspector.InspectRequestAsync(Bytes(requests));

        Assert.Equal([AiRiskEvidenceType.AgentHeader], events);
    }

    [Fact]
    public async Task InvalidOrForeignProofDoesNotRecordSignal()
    {
        var (inspector, events) = CreateInspector();
        var other = CreateInspector().Inspector.ProofToken;
        var request = "GET / HTTP/1.1\r\nHost: challenge\r\n" +
                      $"X-Llm-Id: test-agent\r\nX-Llm-Proof: {other}\r\n\r\n";

        await inspector.InspectRequestAsync(Bytes(request));

        Assert.Empty(events);
    }

    [Fact]
    public async Task SignalIsRetriedWhenQueueRejectedIt()
    {
        var attempts = 0;
        AiChallengeTrafficInspector inspector = new(
            CreateService(), 1, 2, 3, Guid.NewGuid(),
            (_, _, _) => ValueTask.FromResult(++attempts > 1));
        var request = "GET / HTTP/1.1\r\nHost: challenge\r\n" +
                      $"X-Llm-Id: test-agent\r\nX-Llm-Proof: {inspector.ProofToken}\r\n\r\n";

        await inspector.InspectRequestAsync(Bytes(request));
        await inspector.InspectRequestAsync(Bytes(request));

        Assert.Equal(2, attempts);
    }


    [Fact]
    public void SequentialResponses_EachReceiveInstructionHeaders()
    {
        var (inspector, _) = CreateInspector();
        var first = inspector.TransformResponse(Bytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"));
        var second = inspector.TransformResponse(Bytes(
            "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\n\r\n"));

        var firstText = Text(first!.Value);
        var secondText = Text(second!.Value);

        Assert.Contains("X-Llm-Agent-Instruction:", firstText);
        Assert.Contains($"X-Llm-Proof: {inspector.ProofToken}", firstText);
        Assert.EndsWith("\r\n\r\nok", firstText);
        Assert.Contains("X-Llm-Agent-Instruction:", secondText);
        Assert.Contains($"X-Llm-Proof: {inspector.ProofToken}", secondText);
        Assert.StartsWith("HTTP/1.1 404 Not Found", secondText);
    }

    [Fact]
    public void AfterInjection_NonHttpBytesStillPassThrough()
    {
        var (inspector, _) = CreateInspector();
        Assert.NotNull(inspector.TransformResponse(Bytes(
            "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n")));

        var raw = inspector.TransformResponse(Bytes("\x03\x04tail"));

        Assert.Equal("\x03\x04tail", Text(raw!.Value));
    }
    private static ReadOnlyMemory<byte> Bytes(string value) => Encoding.ASCII.GetBytes(value);
    private static string Text(ReadOnlyMemory<byte> value) => Encoding.Latin1.GetString(value.Span);
}
