using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Internal;
using Microsoft.Extensions.Options;

namespace GZCTF.Services;

/// <summary>
/// Platform half of the challenge canary flag loop.
///
/// When an agent self-identifies on a challenge container (AgentHeader or Honeypot signal),
/// the challenge image itself replaces the served flag with a deterministic marked variant
/// computed with the same algorithm below, using the container's Docker ID (readable as
/// /etc/hostname inside the container) as the seed. If a team later submits the marked flag,
/// verification accepts it and records a high-confidence CanaryFlag event.
///
/// Marked flags never leave the platform in logs or events: only the transform is stored.
/// </summary>
public sealed class AiChallengeCanaryService(IOptions<AiDetectionPolicy> options)
{
    private readonly AiDetectionPolicy _policy = options.Value;

    /// <summary>
    /// The canary loop is active only when the whole challenge detection stack is configured.
    /// </summary>
    public bool Enabled =>
        _policy.Enabled && _policy.ChallengeDetectionEnabled && _policy.ChallengeCanaryEnabled;

    /// <summary>
    /// Computes the deterministic marked variant of a flag.
    /// Both this platform service and the container-side swap script MUST use this exact algorithm.
    /// </summary>
    /// <param name="realFlag">The instance flag served by the challenge before arming.</param>
    /// <param name="containerSeed">
    /// The Docker container ID (Container.ContainerId on the platform, /etc/hostname inside the container).
    /// </param>
    public static string MarkFlag(string realFlag, string containerSeed)
    {
        ArgumentNullException.ThrowIfNull(realFlag);
        ArgumentNullException.ThrowIfNull(containerSeed);

        var seedBytes = Encoding.ASCII.GetBytes(containerSeed);
        if (seedBytes.Length == 0)
            seedBytes = [0x47, 0x5a]; // "GZ"

        // Extract the body between the first '{' and the last '}' when both exist.
        var open = realFlag.IndexOf('{');
        var close = realFlag.LastIndexOf('}');
        string prefix, body, suffix;
        if (open >= 0 && close > open)
        {
            prefix = realFlag[..(open + 1)];
            body = realFlag[(open + 1)..close];
            suffix = realFlag[close..];
        }
        else
        {
            prefix = string.Empty;
            body = realFlag;
            suffix = string.Empty;
        }

        if (body.Length == 0)
            return realFlag + "#ai";

        var marked = MarkBody(body, seedBytes);
        return string.Concat(prefix, marked, suffix);
    }

    /// <summary>
    /// Recomputes the marked variant and compares it against the submitted answer in constant time.
    /// </summary>
    public static bool IsMarkedFlag(string realFlag, string containerSeed, string submitted)
    {
        if (string.IsNullOrEmpty(realFlag) || string.IsNullOrEmpty(containerSeed) ||
            string.IsNullOrEmpty(submitted))
            return false;

        var marked = MarkFlag(realFlag, containerSeed);
        if (marked.Length != submitted.Length)
            return false;

        var left = Encoding.UTF8.GetBytes(marked);
        var right = Encoding.UTF8.GetBytes(submitted);
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static string MarkBody(string body, byte[] seedBytes)
    {
        var chars = body.ToCharArray();
        var hexPositions = new List<int>();
        for (var i = 0; i < chars.Length; i++)
        {
            if (IsHex(chars[i]))
                hexPositions.Add(i);
        }

        if (hexPositions.Count > 0)
        {
            // Pick up to three distinct hex positions: first, last, middle.
            var picks = hexPositions.Count switch
            {
                1 => new[] { hexPositions[0] },
                2 => new[] { hexPositions[0], hexPositions[1] },
                _ => new[] { hexPositions[0], hexPositions[^1], hexPositions[hexPositions.Count / 2] }
            };

            for (var i = 0; i < picks.Length; i++)
            {
                var delta = Delta(seedBytes, i);
                chars[picks[i]] = ShiftHex(chars[picks[i]], delta);
            }

            return new string(chars);
        }

        // No hex characters: shift the last printable character so the result still differs.
        var last = chars.Length - 1;
        var value = chars[last];
        if (value is >= '!' and <= '~')
        {
            var delta = Delta(seedBytes, 0);
            chars[last] = (char)('!' + (value - '!' + delta) % 0x5e);
            return new string(chars);
        }

        return body + "#ai";
    }

    private static int Delta(byte[] seedBytes, int round)
    {
        var sum = 0;
        for (var i = 0; i < 4; i++)
            sum += seedBytes[(round * 4 + i) % seedBytes.Length];
        return sum % 15 + 1; // 1..15, never zero: the marked flag always differs
    }

    private static bool IsHex(char c) => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';

    private static char ShiftHex(char c, int delta)
    {
        var value = c switch
        {
            >= '0' and <= '9' => c - '0',
            >= 'a' and <= 'f' => c - 'a' + 10,
            _ => c - 'A' + 10
        };
        var shifted = (value + delta) % 16;
        var keepCase = c is >= 'a' and <= 'f';
        var digit = shifted < 10 ? (char)('0' + shifted) : (char)((keepCase ? 'a' : 'A') + shifted - 10);
        return keepCase ? char.ToLowerInvariant(digit) : char.ToUpperInvariant(digit);
    }

    /// <summary>
    /// Deterministic external event ID for canary flag submissions, so retries stay idempotent.
    /// </summary>
    public Guid CreateSubmissionEventId(int submissionId)
    {
        var secret = Encoding.UTF8.GetBytes(_policy.FingerprintKey ?? string.Empty);
        var source = Encoding.UTF8.GetBytes($"gzctf/canary-submission/v1/{submissionId}");
        var digest = HMACSHA256.HashData(secret, source);
        digest[6] = (byte)((digest[6] & 0x0f) | 0x80);
        digest[8] = (byte)((digest[8] & 0x3f) | 0x80);
        return new Guid(digest.AsSpan(0, 16), bigEndian: true);
    }
}
