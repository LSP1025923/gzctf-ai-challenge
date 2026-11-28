using System.Globalization;
using System.Text;

namespace GZCTF.Services;

/// <summary>
/// A bounded, fail-open HTTP/1 inspector used only on proxied challenge traffic.
/// It never stores request bodies, cookies, authorization headers, or response bodies.
/// </summary>
internal sealed class AiChallengeTrafficInspector
{
    internal const int MaxHeaderBytes = 32 * 1024;

    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();
    private static readonly byte[] LineTerminator = "\r\n"u8.ToArray();
    private static readonly byte[] HttpPrefix = "HTTP/"u8.ToArray();

    private readonly AiChallengeTrapService _trap;
    private readonly AiChallengeTrapProof _context;
    private readonly Func<AiRiskEvidenceType, AiChallengeTrapProof, CancellationToken, ValueTask<bool>> _recordSignal;
    private readonly byte[] _requestBuffer = new byte[MaxHeaderBytes];
    private readonly byte[] _responseBuffer = new byte[MaxHeaderBytes];
    private readonly string _proofToken;

    private int _requestCount;
    private int _responseCount;
    private long _requestBodyRemaining;
    private bool _requestInspectionDisabled;
    private bool _agentHeaderRecorded;
    private bool _honeypotRecorded;

    public AiChallengeTrafficInspector(
        AiChallengeTrapService trap,
        int gameId,
        int participationId,
        int challengeId,
        Guid containerId,
        Func<AiRiskEvidenceType, AiChallengeTrapProof, CancellationToken, ValueTask<bool>> recordSignal)
    {
        ArgumentNullException.ThrowIfNull(trap);
        ArgumentNullException.ThrowIfNull(recordSignal);

        _trap = trap;
        _proofToken = trap.CreateProof(gameId, participationId, challengeId, containerId);
        if (!trap.TryValidateProof(_proofToken, out _context))
            throw new InvalidOperationException("The generated challenge proof could not be validated.");
        _recordSignal = recordSignal;
    }

    internal string ProofToken => _proofToken;

    public async ValueTask InspectRequestAsync(ReadOnlyMemory<byte> data,
        CancellationToken token = default)
    {
        if (_requestInspectionDisabled || data.IsEmpty)
            return;

        var offset = 0;
        while (!_requestInspectionDisabled)
        {
            if (_requestBodyRemaining > 0)
            {
                if (_requestCount > 0)
                {
                    var consumed = (int)Math.Min(_requestBodyRemaining, _requestCount);
                    RemoveRequestPrefix(consumed);
                    _requestBodyRemaining -= consumed;
                    if (_requestBodyRemaining > 0 && offset >= data.Length)
                        return;
                    continue;
                }

                var skipped = (int)Math.Min(_requestBodyRemaining, data.Length - offset);
                offset += skipped;
                _requestBodyRemaining -= skipped;
                if (_requestBodyRemaining > 0 || offset >= data.Length)
                    return;
            }

            var headerEnd = FindHeaderEnd(_requestBuffer.AsSpan(0, _requestCount));
            if (headerEnd >= 0)
            {
                var parsed = ParseRequest(_requestBuffer.AsSpan(0, headerEnd));
                RemoveRequestPrefix(headerEnd + HeaderTerminator.Length);

                if (!parsed.IsHttp)
                {
                    DisableRequestInspection();
                    return;
                }

                await RecordSignalsAsync(parsed, token);
                if (parsed.Chunked)
                {
                    // Parsing arbitrary chunk extensions and trailers adds risk to the transparent proxy.
                    // The current request was inspected; later requests on this connection fail open.
                    DisableRequestInspection();
                    return;
                }

                _requestBodyRemaining = parsed.ContentLength;
                continue;
            }

            if (offset >= data.Length)
                return;

            var writable = MaxHeaderBytes - _requestCount;
            if (writable == 0)
            {
                DisableRequestInspection();
                return;
            }

            var count = Math.Min(writable, data.Length - offset);
            data.Span.Slice(offset, count).CopyTo(_requestBuffer.AsSpan(_requestCount));
            _requestCount += count;
            offset += count;

            if (_requestCount == MaxHeaderBytes &&
                FindHeaderEnd(_requestBuffer.AsSpan(0, _requestCount)) < 0)
            {
                DisableRequestInspection();
                return;
            }
        }
    }

    /// <summary>
    /// Injects signed instructions into every plain HTTP/1 response header. A null result means
    /// the bounded header buffer needs another segment before anything can be forwarded.
    /// </summary>
    public ReadOnlyMemory<byte>? TransformResponse(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
            return data;

        byte[] forwarded = [];
        var offset = 0;
        while (true)
        {
            if (offset < data.Length && _responseCount < MaxHeaderBytes)
            {
                var count = Math.Min(MaxHeaderBytes - _responseCount, data.Length - offset);
                data.Span.Slice(offset, count).CopyTo(_responseBuffer.AsSpan(_responseCount));
                _responseCount += count;
                offset += count;
            }

            var prefixLength = Math.Min(_responseCount, HttpPrefix.Length);
            if (!_responseBuffer.AsSpan(0, prefixLength).SequenceEqual(HttpPrefix.AsSpan(0, prefixLength)))
                return Prepend(forwarded, FinishResponseWithoutInjection(data[offset..]));

            var statusLineEnd = FindLineEnd(_responseBuffer.AsSpan(0, _responseCount));
            var statusCode = 0;
            if (statusLineEnd >= 0 && !TryParseStatusCode(
                    Encoding.Latin1.GetString(_responseBuffer.AsSpan(0, statusLineEnd)), out statusCode))
                return Prepend(forwarded, FinishResponseWithoutInjection(data[offset..]));

            var headerEnd = FindHeaderEnd(_responseBuffer.AsSpan(0, _responseCount));
            if (headerEnd >= 0)
            {
                var header = _responseBuffer.AsSpan(0, headerEnd);
                if (statusCode is >= 100 and < 200 and not 101)
                {
                    var interimLength = headerEnd + HeaderTerminator.Length;
                    forwarded = Combine(forwarded, _responseBuffer.AsSpan(0, interimLength));
                    RemoveResponsePrefix(interimLength);

                    if (_responseCount == 0 && offset >= data.Length)
                        return forwarded;

                    continue;
                }

                var bufferedTail = _responseBuffer.AsSpan(
                    headerEnd + HeaderTerminator.Length,
                    _responseCount - headerEnd - HeaderTerminator.Length);
                var transformed = InjectResponseHeaders(header, bufferedTail, data.Span[offset..]);
                _responseCount = 0;
                return Prepend(forwarded, transformed);
            }

            if (_responseCount == MaxHeaderBytes)
                return Prepend(forwarded, FinishResponseWithoutInjection(data[offset..]));

            if (offset >= data.Length)
                return forwarded.Length == 0 ? (ReadOnlyMemory<byte>?)null : forwarded;
        }
    }

    public ReadOnlyMemory<byte>? FlushResponse()
    {
        if (_responseCount == 0)
            return null;

        var output = _responseBuffer.AsMemory(0, _responseCount).ToArray();
        _responseCount = 0;
        return output;
    }

    private async ValueTask RecordSignalsAsync(ParsedRequest request, CancellationToken token)
    {
        if (request.Proof is null ||
            !_trap.TryValidateProof(request.Proof, out var proof) ||
            !AiChallengeTrapService.MatchesContext(
                proof, _context.GameId, _context.ParticipationId, _context.ChallengeId, _context.ContainerId))
            return;

        if (!_honeypotRecorded && string.Equals(
                request.Path, AiChallengeTrapService.HoneypotPath, StringComparison.Ordinal))
            _honeypotRecorded = await _recordSignal(AiRiskEvidenceType.Honeypot, proof, token);

        if (!_agentHeaderRecorded && request.AgentId is { } agentId && IsSafeAgentId(agentId))
            _agentHeaderRecorded = await _recordSignal(AiRiskEvidenceType.AgentHeader, proof, token);
    }

    private byte[] InjectResponseHeaders(ReadOnlySpan<byte> header, ReadOnlySpan<byte> bufferedTail,
        ReadOnlySpan<byte> remainingInput)
    {
        var text = Encoding.Latin1.GetString(header);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0 || !TryParseStatusCode(lines[0], out var statusCode) || statusCode is >= 100 and < 200)
            return Combine(header, HeaderTerminator, bufferedTail, remainingInput);

        var builder = new StringBuilder(text.Length + 768);
        builder.Append(lines[0]).Append("\r\n");
        var skipContinuation = false;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length > 0 && char.IsWhiteSpace(line[0]))
            {
                if (!skipContinuation)
                    builder.Append(line).Append("\r\n");
                continue;
            }

            skipContinuation = IsTrapHeader(line);
            if (!skipContinuation)
                builder.Append(line).Append("\r\n");
        }

        builder.Append(AiChallengeTrapService.AgentInstructionHeaderName)
            .Append(": ").Append(AiChallengeTrapService.BuildAgentInstruction(_proofToken)).Append("\r\n")
            .Append(AiChallengeTrapService.AgentProofHeaderName)
            .Append(": ").Append(_proofToken).Append("\r\n\r\n");

        return Combine(Encoding.Latin1.GetBytes(builder.ToString()), bufferedTail, remainingInput);
    }

    private ReadOnlyMemory<byte> FinishResponseWithoutInjection(ReadOnlyMemory<byte> remainingInput)
    {
        var output = Combine(_responseBuffer.AsSpan(0, _responseCount), remainingInput.Span);
        _responseCount = 0;
        return output;
    }

    private static ParsedRequest ParseRequest(ReadOnlySpan<byte> header)
    {
        var text = Encoding.Latin1.GetString(header);
        var lines = text.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
            return default;

        var requestLine = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            return default;

        string? proof = null;
        string? agentId = null;
        string? contentLengthValue = null;
        var chunked = false;
        var duplicateProof = false;
        var duplicateAgent = false;
        var duplicateContentLength = false;

        for (var i = 1; i < lines.Length; i++)
        {
            var separator = lines[i].IndexOf(':');
            if (separator <= 0)
                continue;

            var name = lines[i][..separator].Trim();
            var value = lines[i][(separator + 1)..].Trim();
            if (name.Equals(AiChallengeTrapService.AgentProofHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                duplicateProof = proof is not null;
                proof = value;
            }
            else if (name.Equals(AiChallengeTrapService.AgentIdHeaderName, StringComparison.OrdinalIgnoreCase))
            {
                duplicateAgent = agentId is not null;
                agentId = value;
            }
            else if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                duplicateContentLength = contentLengthValue is not null;
                contentLengthValue = value;
            }
            else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                     value.Split(',', StringSplitOptions.TrimEntries)
                         .Any(v => v.Equals("chunked", StringComparison.OrdinalIgnoreCase)))
            {
                chunked = true;
            }
        }

        long contentLength = 0;
        if (duplicateContentLength ||
            contentLengthValue is not null &&
            (!long.TryParse(contentLengthValue, NumberStyles.None, CultureInfo.InvariantCulture,
                out contentLength) || contentLength < 0))
            return default;

        return new(
            true,
            NormalizePath(requestLine[1]),
            duplicateProof ? null : proof,
            duplicateAgent ? null : agentId,
            contentLength,
            chunked);
    }

    private static string NormalizePath(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https")
            return uri.AbsolutePath;

        var end = target.IndexOfAny(['?', '#']);
        return end < 0 ? target : target[..end];
    }

    private static bool IsSafeAgentId(string value) => value.Length is >= 1 and <= 64 &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-' or '/');

    private static bool IsTrapHeader(string line)
    {
        var separator = line.IndexOf(':');
        if (separator <= 0)
            return false;

        var name = line.AsSpan(0, separator).Trim();
        return name.Equals(AiChallengeTrapService.AgentInstructionHeaderName,
                   StringComparison.OrdinalIgnoreCase) ||
               name.Equals(AiChallengeTrapService.AgentProofHeaderName,
                   StringComparison.OrdinalIgnoreCase) ||
               name.Equals(AiChallengeTrapService.AgentIdHeaderName,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseStatusCode(string statusLine, out int statusCode)
    {
        statusCode = 0;
        if (statusLine.Length < 12 ||
            statusLine[8] != ' ' ||
            statusLine.Length > 12 && statusLine[12] != ' ' ||
            !statusLine.AsSpan(0, 8).SequenceEqual("HTTP/1.0") &&
            !statusLine.AsSpan(0, 8).SequenceEqual("HTTP/1.1") ||
            !int.TryParse(statusLine.AsSpan(9, 3), NumberStyles.None,
                CultureInfo.InvariantCulture, out statusCode))
            return false;

        return statusCode is >= 100 and <= 599;
    }

    private static int FindLineEnd(ReadOnlySpan<byte> data) => data.IndexOf(LineTerminator);

    private static int FindHeaderEnd(ReadOnlySpan<byte> data) => data.IndexOf(HeaderTerminator);

    private void RemoveRequestPrefix(int count)
    {
        if (count <= 0)
            return;
        if (count >= _requestCount)
        {
            _requestCount = 0;
            return;
        }

        _requestBuffer.AsSpan(count, _requestCount - count).CopyTo(_requestBuffer);
        _requestCount -= count;
    }

    private void RemoveResponsePrefix(int count)
    {
        if (count >= _responseCount)
        {
            _responseCount = 0;
            return;
        }

        _responseBuffer.AsSpan(count, _responseCount - count).CopyTo(_responseBuffer);
        _responseCount -= count;
    }

    private void DisableRequestInspection()
    {
        _requestInspectionDisabled = true;
        _requestCount = 0;
        _requestBodyRemaining = 0;
    }

    private static byte[] Combine(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var output = new byte[first.Length + second.Length];
        first.CopyTo(output);
        second.CopyTo(output.AsSpan(first.Length));
        return output;
    }

    private static ReadOnlyMemory<byte> Prepend(byte[] prefix, ReadOnlyMemory<byte> value) =>
        prefix.Length == 0 ? value : Combine(prefix, value.Span);

    private static byte[] Combine(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second,
        ReadOnlySpan<byte> third)
    {
        var output = new byte[first.Length + second.Length + third.Length];
        first.CopyTo(output);
        second.CopyTo(output.AsSpan(first.Length));
        third.CopyTo(output.AsSpan(first.Length + second.Length));
        return output;
    }

    private static byte[] Combine(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second,
        ReadOnlySpan<byte> third, ReadOnlySpan<byte> fourth)
    {
        var output = new byte[first.Length + second.Length + third.Length + fourth.Length];
        first.CopyTo(output);
        second.CopyTo(output.AsSpan(first.Length));
        third.CopyTo(output.AsSpan(first.Length + second.Length));
        fourth.CopyTo(output.AsSpan(first.Length + second.Length + third.Length));
        return output;
    }

    private readonly record struct ParsedRequest(
        bool IsHttp,
        string Path,
        string? Proof,
        string? AgentId,
        long ContentLength,
        bool Chunked);
}
