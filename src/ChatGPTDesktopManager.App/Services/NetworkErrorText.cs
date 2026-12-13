using System.Globalization;
using ChatGPTDesktopManager.Application.Diagnostics;

namespace ChatGPTDesktopManager.App.Services;

internal static class NetworkErrorText
{
    public static string Describe(string operationKey, NetworkFailure error) =>
        string.Format(CultureInfo.CurrentCulture, Strings.Get(operationKey), Describe(error));

    public static string Describe(NetworkFailure error)
    {
        if (error.HttpStatus is { } code)
        {
            var key = code switch
            {
                407 => "NetworkProxyRequired",
                403 => "NetworkForbidden",
                408 or 504 => "NetworkTimeout",
                429 => "NetworkLimited",
                404 => "NetworkMissing",
                >= 500 => "NetworkService",
                _ => "NetworkHttp"
            };
            return string.Format(CultureInfo.CurrentCulture, Strings.Get(key), code);
        }

        return Strings.Get(error.Field switch
        {
            "network=dns" => "NetworkDns",
            "network=tls" => "NetworkTls",
            "network=proxy" => "NetworkProxy",
            "network=interrupted" => "NetworkInterrupted",
            _ => "NetworkConnection"
        });
    }
}
