using System.Globalization;

namespace ChatGPTDesktopManager.Application.Diagnostics;

// Only these values can cross the diagnostics boundary. Exception text may contain signed URLs.
public sealed record NetworkFailure
{
    private static readonly NetworkFailure Dns = new("network=dns");
    private static readonly NetworkFailure Tls = new("network=tls");
    private static readonly NetworkFailure Proxy = new("network=proxy");
    private static readonly NetworkFailure Connection = new("network=connection");
    private static readonly NetworkFailure Interrupted = new("network=interrupted");

    private NetworkFailure(string field, int? httpStatus = null) => (Field, HttpStatus) = (field, httpStatus);

    public string Field { get; }
    public int? HttpStatus { get; }

    public static NetworkFailure? From(Exception error) => error switch
    {
        HttpRequestException { StatusCode: { } status } => FromStatus((int)status),
        HttpRequestException request => FromReason(request.HttpRequestError),
        HttpIOException response => FromReason(response.HttpRequestError),
        EndOfStreamException => Interrupted,
        _ => null
    };

    private static NetworkFailure? FromReason(HttpRequestError reason) => reason switch
    {
        HttpRequestError.NameResolutionError => Dns,
        HttpRequestError.SecureConnectionError => Tls,
        HttpRequestError.ProxyTunnelError => Proxy,
        HttpRequestError.ConnectionError => Connection,
        HttpRequestError.ResponseEnded => Interrupted,
        _ => null
    };

    private static NetworkFailure? FromStatus(int status) => status is >= 400 and <= 599
        ? new(FormattableString.Invariant($"http-status={status}"), status) : null;

    public static NetworkFailure? Parse(ReadOnlySpan<char> field)
    {
        const string prefix = "http-status=";
        if (field.Length == prefix.Length + 3 && field.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(field[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var status))
            return FromStatus(status);

        return field switch
        {
            "network=dns" => Dns,
            "network=tls" => Tls,
            "network=proxy" => Proxy,
            "network=connection" => Connection,
            "network=interrupted" => Interrupted,
            _ => null
        };
    }
}
