using System;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The kinds of failure a Plaiful call reports. Compare <see cref="PlaifulError.Code"/> with these constants.
    /// </summary>
    public static class PlaifulErrorCode
    {
        /// <summary>No response: offline, DNS, TLS, or the connection dropped. For a write the outcome is unknown.</summary>
        public const string Network = "network";

        /// <summary>The request took longer than its timeout (or the server answered <c>408</c>).</summary>
        public const string Timeout = "timeout";

        /// <summary>The caller cancelled the request.</summary>
        public const string Cancelled = "cancelled";

        /// <summary>A required setting (gateway URL, CDN, token provider) is missing. Nothing was sent.</summary>
        public const string NotConfigured = "not_configured";

        /// <summary><c>401</c>, or nobody is signed in. The token was refreshed once and retried before this was reported.</summary>
        public const string Unauthorized = "unauthorized";

        /// <summary>
        /// <c>403</c>. When <see cref="PlaifulError.IsNotApproved"/> is true the account isn't on the product's access
        /// list: show the access screen. Other 403s (<c>wrong_firebase_project</c>, <c>product_mismatch</c>) are setup errors.
        /// </summary>
        public const string Forbidden = "forbidden";

        /// <summary><c>404</c>, or (for assets) the file isn't on the CDN under any extension tried.</summary>
        public const string NotFound = "not_found";

        /// <summary><c>409</c>: a version conflict. Reload; don't overwrite.</summary>
        public const string Conflict = "conflict";

        /// <summary><c>402</c>: the player's balance is short (the wallet's <c>insufficient</c>). Nothing was spent.</summary>
        public const string Insufficient = "insufficient";

        /// <summary><c>429</c> after the retries the policy allows. Back off.</summary>
        public const string Throttled = "throttled";

        /// <summary>Any other <c>4xx</c>: the request was refused as malformed.</summary>
        public const string BadRequest = "bad_request";

        /// <summary><c>5xx</c> after the retries the policy allows.</summary>
        public const string Server = "server";

        /// <summary>A success status with a body the SDK couldn't read (not JSON, the wrong shape, not an image).</summary>
        public const string InvalidResponse = "invalid_response";
    }

    /// <summary>
    /// Why a Plaiful call failed. Every SDK call reports failures this way instead of throwing.
    /// </summary>
    public sealed class PlaifulError
    {
        /// <summary>The server error code the platform sends when an account isn't on a product's access list.</summary>
        public const string NotApprovedServerCode = "not_approved";

        /// <summary>Creates an error.</summary>
        /// <param name="code">One of the <see cref="PlaifulErrorCode"/> constants.</param>
        /// <param name="status">The HTTP status, or 0 when no response was received.</param>
        /// <param name="serverCode">The server's own error code (for example <c>not_approved</c>), when it sent one.</param>
        /// <param name="message">A readable explanation.</param>
        public PlaifulError(string code, int status, string serverCode, string message)
            : this(code, status, serverCode, message, null)
        {
        }

        /// <summary>Creates an error with the server's error body.</summary>
        /// <param name="code">One of the <see cref="PlaifulErrorCode"/> constants.</param>
        /// <param name="status">The HTTP status, or 0 when no response was received.</param>
        /// <param name="serverCode">The server's own error code, when it sent one.</param>
        /// <param name="message">A readable explanation.</param>
        /// <param name="details">The server's error body as JSON (for example the wallet's <c>problems</c>), or null.</param>
        public PlaifulError(string code, int status, string serverCode, string message, JObject details)
        {
            Code = code ?? throw new ArgumentNullException(nameof(code));
            Status = status;
            ServerCode = string.IsNullOrEmpty(serverCode) ? null : serverCode;
            Message = string.IsNullOrEmpty(message) ? DefaultMessage(code, status) : message;
            Details = details;
        }

        /// <summary>One of the <see cref="PlaifulErrorCode"/> constants.</summary>
        public string Code { get; }

        /// <summary>The HTTP status, or 0 when no response was received.</summary>
        public int Status { get; }

        /// <summary>The server's own error code (for example <c>not_approved</c> or <c>profile_version_conflict</c>), or null.</summary>
        public string ServerCode { get; }

        /// <summary>A readable explanation, suitable for logs and developer-facing messages.</summary>
        public string Message { get; }

        /// <summary>The server's error body when it was a JSON object (extra fields such as <c>problems</c>), or null.</summary>
        public JObject Details { get; }

        /// <summary>True for <c>403 not_approved</c>: the account isn't on the product's access list.</summary>
        public bool IsNotApproved => Code == PlaifulErrorCode.Forbidden && ServerCode == NotApprovedServerCode;

        /// <summary>True when the same request might succeed later (network, timeout, 429, 5xx).</summary>
        public bool IsTransient =>
            Code == PlaifulErrorCode.Network || Code == PlaifulErrorCode.Timeout ||
            Code == PlaifulErrorCode.Throttled || Code == PlaifulErrorCode.Server;

        /// <summary>Maps an HTTP status (and the server's error code, if any) to an error.</summary>
        public static PlaifulError FromStatus(int status, string serverCode = null, string message = null)
        {
            return new PlaifulError(CodeForStatus(status), status, serverCode, message);
        }

        /// <summary>Maps an HTTP status, the server's code and its error body to an error.</summary>
        public static PlaifulError FromStatus(int status, string serverCode, string message, JObject details)
        {
            return new PlaifulError(CodeForStatus(status), status, serverCode, message, details);
        }

        /// <summary>The <see cref="PlaifulErrorCode"/> for an HTTP status.</summary>
        public static string CodeForStatus(int status)
        {
            if (status <= 0) return PlaifulErrorCode.Network;
            if (status == 401) return PlaifulErrorCode.Unauthorized;
            if (status == 402) return PlaifulErrorCode.Insufficient;
            if (status == 403) return PlaifulErrorCode.Forbidden;
            if (status == 404) return PlaifulErrorCode.NotFound;
            if (status == 408) return PlaifulErrorCode.Timeout;
            if (status == 409) return PlaifulErrorCode.Conflict;
            if (status == 429) return PlaifulErrorCode.Throttled;
            if (status >= 500 && status <= 599) return PlaifulErrorCode.Server;
            if (status >= 400 && status <= 499) return PlaifulErrorCode.BadRequest;
            return PlaifulErrorCode.InvalidResponse;
        }

        /// <summary>A missing setting; nothing was sent.</summary>
        public static PlaifulError NotConfigured(string message)
        {
            return new PlaifulError(PlaifulErrorCode.NotConfigured, 0, null, message);
        }

        /// <summary>No response was received.</summary>
        public static PlaifulError Network(string message)
        {
            return new PlaifulError(PlaifulErrorCode.Network, 0, null, message);
        }

        /// <summary>The request timed out.</summary>
        public static PlaifulError Timeout(string message = null)
        {
            return new PlaifulError(PlaifulErrorCode.Timeout, 0, null, message ?? "The request timed out.");
        }

        /// <summary>The caller cancelled.</summary>
        public static PlaifulError Cancelled()
        {
            return new PlaifulError(PlaifulErrorCode.Cancelled, 0, null, "The request was cancelled.");
        }

        /// <summary>A success status with a body the SDK couldn't use.</summary>
        public static PlaifulError InvalidResponse(int status, string message)
        {
            return new PlaifulError(PlaifulErrorCode.InvalidResponse, status, null, message);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            var status = Status > 0 ? " " + Status : string.Empty;
            var server = ServerCode != null ? " (" + ServerCode + ")" : string.Empty;
            return Code + status + server + ": " + Message;
        }

        private static string DefaultMessage(string code, int status)
        {
            return status > 0 ? "The server answered " + status + "." : code;
        }
    }
}
