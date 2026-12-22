using System.Globalization;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal static class RequestSettlement
{
    /// <summary>Throws when an answer did not reach the server; a request that is no longer pending needs none.</summary>
    public static void EnsureSettled(this OpenCodeResponse response, string request)
    {
        if (response.IsError && response.Error is not (PermissionNotFoundError or FormNotFoundError or FormAlreadySettledError))
        {
            var status = response.Status.ToString(CultureInfo.InvariantCulture);
            throw new OpenCodeApiException($"The {request} failed with HTTP {status} ({response.Error?.Tag ?? "untyped"}).",
                response.Status, response.Error, response.RawBody);
        }
    }
}
