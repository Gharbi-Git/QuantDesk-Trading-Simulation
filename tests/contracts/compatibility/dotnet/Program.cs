using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;

if (args.Length != 2) throw new ArgumentException("Expected input and output paths.");
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
};
var cases = JsonSerializer.Deserialize<WireCase[]>(File.ReadAllText(args[0]), options)
    ?? throw new InvalidDataException("Missing batch");
var output = cases.Select(c => c with { Payload = QecModels.RoundTrip(c.Schema, c.Payload, options) }).ToArray();
File.WriteAllText(args[1], JsonSerializer.Serialize(output, options), new UTF8Encoding(false));
internal sealed record WireCase(string Name, string Schema, string Payload);
