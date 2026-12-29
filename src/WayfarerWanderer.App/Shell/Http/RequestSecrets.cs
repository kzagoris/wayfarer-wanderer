// After Passenger 72381699e src/Passenger.App/Endpoints/RequestSecrets.cs, MIT (notices/Passenger/LICENSE): the secrets
// typed out in a request, and Wayfarer's own rule for what a request or an answer shows of one.
namespace WayfarerWanderer.App.Shell.Http;

/// <summary>What of a request and its answer is a secret, by <see cref="ContainerSecrets"/>' one rule and the headers that
/// carry credentials: never listed, said or logged but as dots, and warned of where it is typed out in an .http file,
/// which people commit.</summary>
public static class RequestSecrets
{
    /// <summary>Headers that carry credentials under a name <see cref="ContainerSecrets.Secret(string)"/> does not read as a
    /// secret's.</summary>
    private static readonly HashSet<string> Credentials = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "Set-Cookie2", "X-Auth", "X-Session", "X-Session-Id", "X-Csrf", "Authentication-Info",
    };

    /// <summary>Whether a header's, a variable's or a query's name is a secret's.</summary>
    public static bool Named(string name) => Credentials.Contains(name) || ContainerSecrets.Secret(name);

    /// <summary>Whether a header's or a variable's value is a secret written out, by its name or by what it holds (Bearer
    /// credentials, a URL's password); one a variable stands in is the person's own way to keep it out.</summary>
    public static bool WrittenOut(string name, string value) =>
        value.Length > 0 && !value.Contains("{{", StringComparison.Ordinal) && (Named(name) || ContainerSecrets.InValueMasks(value));

    /// <summary>A header's value as it is shown.</summary>
    public static string Header(string name, string value) => value.Length > 0 && Named(name) ? ContainerSecrets.Masked : ContainerSecrets.InOutput(value);

    /// <summary>A URL, a title or an error as it is shown, any secret known by the words around it masked.</summary>
    public static string Shown(string said) => ContainerSecrets.InOutput(said);
}
