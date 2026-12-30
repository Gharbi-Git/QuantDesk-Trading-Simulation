using System.Net;
using System.Text.RegularExpressions;

namespace QuantDesk.Modules.MarketData.Application.Explorer;

public static class XetraReferenceDiscovery
{
    public static readonly Uri LandingPage = new("https://www.cashmarket.deutsche-boerse.com/cash-en/trading/Tradable-Instruments-Xetra/xetra");
    private static readonly Regex Href = new("""(?:^|[\s<])href\s*=\s*(?:"([^"]+)"|'([^']+)')""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromSeconds(1));
    private static readonly Regex Path = new(@"^/resource/blob/[0-9]+/[0-9a-f]{32,64}/data/t7-xetr-allTradableInstruments\.csv$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromSeconds(1));

    public static Uri Find(string html)
    {
        if (html.Length > 4 * 1024 * 1024) throw new ArgumentException("Xetra landing page too large.");
        var candidates = new HashSet<Uri>();
        foreach (Match match in Href.Matches(html))
        {
            var href = WebUtility.HtmlDecode(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
            if (href.Length > 1024 || !Uri.TryCreate(LandingPage, href, out var uri) ||
                uri.Host != LandingPage.Host || !Path.IsMatch(uri.AbsolutePath)) continue;
            try { candidates.Add(ExplorerRules.XetraUri(uri.AbsoluteUri)); }
            catch (InvalidOperationException) { /* Not an approved direct CSV. */ }
        }
        if (candidates.Count != 1) throw new ArgumentException("Missing or ambiguous official Xetra CSV link.");
        return candidates.Single();
    }
}
