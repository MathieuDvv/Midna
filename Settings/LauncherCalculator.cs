using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Midna.Settings;

internal static class LauncherCalculator
{
    private const string Number = @"[-+]?(?:\d+(?:\.\d+)?|\.\d+)";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Conversion = new($@"^({Number})\s*([a-z°]+)\s+(?:in|to)\s+([a-z°]+)$", Options);
    private static readonly Regex Percentage = new($@"^({Number})\s*(?:%|percent)\s+of\s+({Number})$", Options);
    private static readonly Regex Time = new(@"^(\d{1,2}(?::\d{2})?\s*(?:am|pm)?)\s+(.+?)\s+(?:in|to)\s+(.+)$", Options);
    private static readonly Dictionary<string, (string Dimension, double Factor, double Offset)> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mm"] = ("length", .001, 0), ["cm"] = ("length", .01, 0), ["m"] = ("length", 1, 0),
        ["km"] = ("length", 1000, 0), ["in"] = ("length", .0254, 0), ["ft"] = ("length", .3048, 0),
        ["yd"] = ("length", .9144, 0), ["mi"] = ("length", 1609.344, 0),
        ["g"] = ("mass", .001, 0), ["kg"] = ("mass", 1, 0), ["lb"] = ("mass", .45359237, 0),
        ["lbs"] = ("mass", .45359237, 0), ["oz"] = ("mass", .028349523125, 0),
        ["ml"] = ("volume", .001, 0), ["l"] = ("volume", 1, 0), ["gal"] = ("volume", 3.785411784, 0),
        ["s"] = ("time", 1, 0), ["min"] = ("time", 60, 0), ["h"] = ("time", 3600, 0),
        ["b"] = ("data", 1, 0), ["kb"] = ("data", 1e3, 0), ["mb"] = ("data", 1e6, 0), ["gb"] = ("data", 1e9, 0),
        ["kib"] = ("data", 1024, 0), ["mib"] = ("data", 1048576, 0), ["gib"] = ("data", 1073741824, 0),
        ["c"] = ("temperature", 1, 0), ["f"] = ("temperature", 5d / 9, -160d / 9), ["k"] = ("temperature", 1, -273.15)
    };
    private static readonly Dictionary<string, string> Zones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Paris"] = "Romance Standard Time", ["London"] = "GMT Standard Time", ["Berlin"] = "W. Europe Standard Time",
        ["New York"] = "Eastern Standard Time", ["Los Angeles"] = "Pacific Standard Time", ["Chicago"] = "Central Standard Time",
        ["Tokyo"] = "Tokyo Standard Time", ["Sydney"] = "AUS Eastern Standard Time", ["Singapore"] = "Singapore Standard Time",
        ["PT"] = "Pacific Standard Time", ["ET"] = "Eastern Standard Time", ["India"] = "India Standard Time"
    };
    private static readonly Dictionary<string, int> FixedZones = new(StringComparer.OrdinalIgnoreCase)
        { ["PST"] = -8, ["PDT"] = -7, ["EST"] = -5, ["EDT"] = -4, ["UTC"] = 0, ["GMT"] = 0, ["CET"] = 1, ["CEST"] = 2 };
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static Task<(DateTime Date, Dictionary<string, double> Rates)?>? rateRequest;
    private static DateTime nextRates;

    internal static async Task<LauncherResult?> Calculate(string query, CancellationToken token)
    {
        string expression = query.TrimStart('=').Trim();
        if (expression.Length > 160) return null;
        var percent = Percentage.Match(expression);
        if (percent.Success) return Numeric(Parse(percent.Groups[1].Value) * Parse(percent.Groups[2].Value) / 100);
        if (expression.EndsWith('%') && double.TryParse(expression[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double fraction))
            return Numeric(fraction / 100);
        if (expression.StartsWith("days until ", StringComparison.OrdinalIgnoreCase))
        {
            string date = expression[11..].Trim();
            string[] monthDay = ["MMM d", "MMMM d", "d MMM", "d MMMM", "M/d", "d/M"];
            bool recurring = DateTime.TryParseExact(date, monthDay, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out var target) ||
                DateTime.TryParseExact(date, monthDay, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out target);
            if (recurring || DateTime.TryParse(date, CultureInfo.CurrentCulture, DateTimeStyles.None, out target) ||
                DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out target))
            {
                var now = DateTime.Today;
                if (recurring && target < now)
                    target = target.AddYears(1);
                return Numeric((target.Date - now).Days, " days");
            }
        }
        var conversion = Conversion.Match(expression);
        if (conversion.Success)
        {
            string from = conversion.Groups[2].Value.TrimStart('°'), to = conversion.Groups[3].Value.TrimStart('°');
            double amount = Parse(conversion.Groups[1].Value);
            if (Units.TryGetValue(from, out var source) && Units.TryGetValue(to, out var destination) &&
                source.Dimension == destination.Dimension)
                return Numeric((amount * source.Factor + source.Offset - destination.Offset) / destination.Factor,
                    " " + conversion.Groups[3].Value);
            if (from.Length == 3 && to.Length == 3 && from.All(char.IsAsciiLetterUpper) && to.All(char.IsAsciiLetterUpper))
            {
                await Task.Delay(220, token);
                if (rateRequest is null || DateTime.UtcNow >= nextRates)
                {
                    nextRates = DateTime.UtcNow.AddMinutes(2);
                    rateRequest = FetchRates();
                }
                var rates = await rateRequest.WaitAsync(token);
                if (rates is { } feed && feed.Rates.TryGetValue(from, out double left) && feed.Rates.TryGetValue(to, out double right))
                    return Numeric(amount / left * right, " " + to, $"ECB reference rate · {feed.Date:d}");
            }
        }
        var time = Time.Match(expression);
        if (time.Success && DateTime.TryParseExact(time.Groups[1].Value.Replace(" ", "").ToUpperInvariant(),
            ["hhtt", "htt", "h:mmtt", "hh:mmtt", "H:mm", "HH:mm", "H", "HH"], CultureInfo.InvariantCulture,
            DateTimeStyles.NoCurrentDateDefault, out var clock) &&
            Zone(time.Groups[2].Value) is { } start && Zone(time.Groups[3].Value) is { } end)
        {
            var day = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, start).Date;
            var local = day + clock.TimeOfDay;
            if (!start.IsInvalidTime(local))
            {
                var result = TimeZoneInfo.ConvertTime(local, start, end);
                string value = result.ToString("t") + " " + time.Groups[3].Value;
                if (result.Date != day) value += " · " + result.ToString("ddd, MMM d");
                return new(value, "Copy converted time", value, LauncherKind.Calculation);
            }
        }
        return LauncherSearch.Calculate(query);
    }

    private static double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    private static LauncherResult? Numeric(double number, string suffix = "", string detail = "Copy calculation result")
    {
        if (!double.IsFinite(number)) return null;
        string value = number.ToString("0.##########", CultureInfo.InvariantCulture);
        return new(value + suffix, detail, value, LauncherKind.Calculation);
    }

    private static TimeZoneInfo? Zone(string name)
    {
        if (FixedZones.TryGetValue(name, out int hours))
            return TimeZoneInfo.CreateCustomTimeZone(name, TimeSpan.FromHours(hours), name, name);
        return TimeZoneInfo.TryFindSystemTimeZoneById(Zones.GetValueOrDefault(name, name), out var zone) ? zone : null;
    }

    private static async Task<(DateTime, Dictionary<string, double>)?> FetchRates()
    {
        try
        {
            string xml = await Client.GetStringAsync("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml");
            var day = XDocument.Parse(xml).Descendants().First(node => node.Attribute("time") is not null);
            var rates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["EUR"] = 1 };
            foreach (var rate in day.Elements())
                if (rate.Attribute("currency") is { } currency && rate.Attribute("rate") is { } number)
                    rates[currency.Value] = Parse(number.Value);
            nextRates = DateTime.UtcNow.AddHours(2);
            return (DateTime.Parse(day.Attribute("time")!.Value, CultureInfo.InvariantCulture), rates);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or System.Xml.XmlException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }
}
