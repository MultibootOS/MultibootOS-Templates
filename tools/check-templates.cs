#:property PublishAot=false
// Checks what is in the template files before anything signs them; run it with the .NET 10 SDK:
//   dotnet run tools/check-templates.cs -- templates/*.json
// It reads JSON as the builder does (comments and trailing commas allowed) and applies the builder's rules that need nothing from the
// builder itself. "mbos template check" in the builder is the full check (ROM kinds, hardware, a planned card).
using System.Text.Json;

// Every rule must still refuse its broken example, or a pass below would mean nothing.
const string Good = """{"name": "A", "bootMenu": {"label": "A", "flag": "a", "startsFrom": "DH0"}, "versions": [{"id": "a-1", "partitions": [{"device": "DH0", "volume": "V", "size": 2, "smallest": 1, "bootable": true}, {"device": "DH1", "volume": "W", "size": 1}]}]}""";
var selfTest = new List<(string Name, bool Refused)> { ("a good file", Problems([("a", "// comment\n" + Good.Replace("1}]}]}", "1},]}]}"))]).Count == 0) };
foreach (var (what, from, to) in new[]
{
    ("not JSON", Good, "{\n"), ("a property twice", "\"size\": 2", "\"size\": 2, \"size\": 3"), ("a wrong type", "\"size\": 2", "\"size\": \"big\""),
    ("no versions", "\"versions\"", "\"version\""), ("no boot menu", "\"bootMenu\"", "\"menu\""), ("no id", "\"id\"", "\"ident\""),
    ("no size", "\"size\": 2, ", ""), ("smallest above size", "\"smallest\": 1", "\"smallest\": 3"), ("smallest of 0", "\"smallest\": 1", "\"smallest\": 0"),
    ("a device twice", "DH1", "dh0"), ("an unknown boot device", "\"startsFrom\": \"DH0\"", "\"startsFrom\": \"DH9\""),
    ("a boot device that is not bootable", ", \"bootable\": true", ""), ("from without geometry of its own", "\"size\": 1", "\"size\": 1, \"from\": {\"partition\": 1}"),
})
    selfTest.Add((what, Problems([("a", Good.Replace(from, to))]).Count > 0));
selfTest.Add(("two files with the same id, flag and devices", Problems([("a", Good), ("b", Good)]).Count == 4));
if (selfTest.Where(t => !t.Refused).ToList() is { Count: > 0 } failed)
{
    Console.Error.WriteLine($"The checker itself is broken: {string.Join(", ", failed.Select(t => t.Name))}.");
    return 2;
}

if (args.Length == 0) { Console.Error.WriteLine("usage: check-templates.cs <template file>..."); return 2; }
var problems = Problems([.. args.Select(f => (Path.GetFileName(f), File.ReadAllText(f)))]);
foreach (var p in problems) Console.Error.WriteLine(p);
Console.WriteLine(problems.Count == 0 ? $"{args.Length} template files are good." : $"{problems.Count} problem(s).");
return problems.Count == 0 ? 0 : 1;

static List<string> Problems(List<(string Name, string Text)> files)
{
    var problems = new List<string>();
    var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // "device DH0" -> the file that has it
    foreach (var (file, text) in files)
    {
        Distribution d;
        try
        {
            // Parsed whole first: that refuses a property written twice anywhere, also in the fields not read below.
            JsonDocument.Parse(text, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false }).Dispose();
            d = JsonSerializer.Deserialize<Distribution>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                ?? throw new JsonException("The file is empty.");
        }
        catch (JsonException e) { problems.Add($"{file}: {e.Message}"); continue; }

        void Bad(string what) => problems.Add($"{file}: {what}");
        // Two distributions can be on one card, so they cannot share these. Versions of one distribution can share devices.
        void Claim(string kind, string value) { if (!used.TryAdd($"{kind} {value}", file) && used[$"{kind} {value}"] != file) Bad($"the {kind} {value} is also in {used[$"{kind} {value}"]}."); }

        if (string.IsNullOrWhiteSpace(d.Name)) Bad("there is no \"name\".");
        if (string.IsNullOrWhiteSpace(d.BootMenu?.Label)) Bad("there is no \"bootMenu\" with a \"label\".");
        if (d.BootMenu?.Flag is { } flag) Claim("flag", flag);
        if (d.Versions is not { Count: > 0 }) { Bad("there are no \"versions\"."); continue; }
        foreach (var twice in d.Versions.GroupBy(v => v.Id).Where(g => g.Count() > 1)) Bad($"the id {twice.Key} is used twice.");
        foreach (var v in d.Versions)
        {
            if (string.IsNullOrWhiteSpace(v.Id)) Bad("a version has no \"id\"."); else Claim("id", v.Id);
            var parts = v.Partitions ?? [];
            foreach (var twice in parts.GroupBy(p => p.Device, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) Bad($"{v.Id}: {twice.Key} is listed twice.");
            foreach (var p in parts)
            {
                if (string.IsNullOrWhiteSpace(p.Device)) Bad($"{v.Id}: a partition has no \"device\"."); else Claim("device", p.Device);
                if (p.Size <= 0) Bad($"{v.Id}: {p.Device} has no size.");
                if (p.Smallest <= 0 || p.Smallest > p.Size) Bad($"{v.Id}: {p.Device}'s smallest ({p.Smallest}) must be above 0 and at most its size ({p.Size}).");
                if (p.From is not null && v.Geometry is null) Bad($"{v.Id}: {p.Device} is taken from the source, so the version needs its \"geometry\".");
            }
            if (d.BootMenu?.StartsFrom is { } boot && !parts.Any(p => p.Bootable && string.Equals(p.Device, boot, StringComparison.OrdinalIgnoreCase)))
                Bad($"{v.Id}: it starts from {boot}, which is not one of its bootable partitions.");
        }
    }
    return problems;
}

// Only the fields checked here; the builder's DistributionFile has them all.
record Distribution(string? Name, BootMenu? BootMenu, List<Release>? Versions);
record BootMenu(string? Label, string? Flag, string? StartsFrom);
record Release(string? Id, JsonElement? Geometry, List<Partition>? Partitions);
record Partition(string? Device, double Size, double? Smallest, JsonElement? From, bool Bootable);
