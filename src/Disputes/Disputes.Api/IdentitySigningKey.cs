using DisputePortal.BuildingBlocks.Hosting;

namespace DisputePortal.Disputes.Api;

/// <summary>
/// The keys the gateway signs identities with (see <see cref="IdentitySignature"/>): the current one and, during a
/// rotation, the previous one, so requests signed by gateways that haven't restarted yet are still accepted. No key
/// only in development, where unsigned identity headers are accepted so the API can be called directly while working.
/// </summary>
internal sealed class IdentitySigningKey(byte[]? key, byte[]? previousKey = null)
{
    /// <summary>Whether the request's identity headers carry the gateway's valid signature for this request.</summary>
    public bool Accepts(HttpContext http, SignedIdentity identity)
    {
        if (key is null)
        {
            return true;
        }

        var signature = http.Request.Headers[IdentitySignature.Header].ToString();
        var now = (http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        var path = http.Request.Path.Value ?? "/";
        return IdentitySignature.Verify(key, signature, now, http.Request.Method, path, identity)
            || (previousKey is not null && IdentitySignature.Verify(previousKey, signature, now, http.Request.Method, path, identity));
    }
}
