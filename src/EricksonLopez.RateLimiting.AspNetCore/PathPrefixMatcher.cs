// Copyright © Erickson Lopez. MIT License.
using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace EricksonLopez.RateLimiting.AspNetCore;

/// <summary>
/// Evaluates canonicalized, traversal-resistant segment path prefix exclusions for ASP.NET Core rate-limiting and defensive lockout middleware.
/// </summary>
internal static class PathPrefixMatcher
{
    public static bool IsExcluded(PathString requestPath, IList<string> excludedPrefixes)
    {
        if (excludedPrefixes.Count == 0 || string.IsNullOrEmpty(requestPath.Value))
        {
            return false;
        }

        var path = CanonicalizePath(requestPath.Value);

        for (var i = 0; i < excludedPrefixes.Count; i++)
        {
            var rawPrefix = excludedPrefixes[i];
            if (string.IsNullOrWhiteSpace(rawPrefix))
            {
                continue;
            }

            var prefix = CanonicalizePath(rawPrefix.Trim());

            if (prefix.Length == 1 && prefix[0] == '/')
            {
                return true;
            }

            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (path.Length == prefix.Length || path[prefix.Length] == '/'))
            {
                return true;
            }
        }

        return false;
    }

    internal static string CanonicalizePath(string rawPath)
    {
        var decoded = DecodeAsciiPathEscapes(rawPath);

        var segments = new List<string>(8);
        var span = decoded.AsSpan();
        var index = 0;

        while (index < span.Length)
        {
            while (index < span.Length && (span[index] == '/' || span[index] == '\\'))
            {
                index++;
            }

            if (index >= span.Length)
            {
                break;
            }

            var start = index;
            while (index < span.Length && span[index] != '/' && span[index] != '\\')
            {
                index++;
            }

            var segment = span.Slice(start, index - start);
            if (segment.Length == 1 && segment[0] == '.')
            {
                continue;
            }

            if (segment.Length == 2 && segment[0] == '.' && segment[1] == '.')
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(segment.ToString());
        }

        if (segments.Count == 0)
        {
            return "/";
        }

        var sb = new StringBuilder(decoded.Length + 1);
        for (var i = 0; i < segments.Count; i++)
        {
            sb.Append('/');
            sb.Append(segments[i]);
        }

        return sb.ToString();
    }

    private static string DecodeAsciiPathEscapes(string input)
    {
        if (!input.Contains('%', StringComparison.Ordinal))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        var i = 0;
        while (i < input.Length)
        {
            if (input[i] == '%' &&
                i + 2 < input.Length &&
                TryParseHexNibble(input[i + 1], out var hi) &&
                TryParseHexNibble(input[i + 2], out var lo))
            {
                var byteVal = (hi << 4) | lo;
                if (byteVal >= 0x20 && byteVal <= 0x7E)
                {
                    sb.Append((char)byteVal);
                    i += 3;
                    continue;
                }
            }

            sb.Append(input[i]);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryParseHexNibble(char ch, out int value)
    {
        if (ch >= '0' && ch <= '9')
        {
            value = ch - '0';
            return true;
        }

        if (ch >= 'a' && ch <= 'f')
        {
            value = (ch - 'a') + 10;
            return true;
        }

        if (ch >= 'A' && ch <= 'F')
        {
            value = (ch - 'A') + 10;
            return true;
        }

        value = 0;
        return false;
    }
}
