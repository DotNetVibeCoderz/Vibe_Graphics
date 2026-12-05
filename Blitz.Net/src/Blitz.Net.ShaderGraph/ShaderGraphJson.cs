using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blitz.Net.ShaderGraph;

internal sealed class GraphDto
{
    public int Version { get; set; } = 1;
    public string Name { get; set; } = "graph";
    public string? Description { get; set; }
    public List<NodeDto> Nodes { get; set; } = [];
    public List<LinkDto> Links { get; set; } = [];
}

internal sealed class NodeDto
{
    public int Id { get; set; }
    public string Kind { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public Dictionary<string, string>? Props { get; set; }
    public Dictionary<string, float[]>? Inputs { get; set; }
}

internal sealed class LinkDto
{
    public int From { get; set; }
    public string FromPort { get; set; } = "";
    public int To { get; set; }
    public string ToPort { get; set; } = "";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(GraphDto))]
internal sealed partial class ShaderGraphJsonContext : JsonSerializerContext;

/// <summary>
/// The <c>.shadergraph.json</c> format (version 1): <c>{ version, name, description, nodes: [{ id, kind, x, y, props, inputs }],
/// links: [{ from, fromPort, to, toPort }] }</c>. Source-generated System.Text.Json: no reflection, Native AOT safe.
/// </summary>
public static class ShaderGraphJson
{
    public const int CurrentVersion = 1;

    public static string Serialize(ShaderGraph g, bool indented = true)
    {
        var dto = new GraphDto { Name = g.Name, Description = g.Description };
        foreach (var n in g.Nodes.OrderBy(n => n.Id))
            dto.Nodes.Add(new NodeDto
            {
                Id = n.Id, Kind = n.Kind, X = n.Position.X, Y = n.Position.Y,
                Props = n.Properties.Count > 0 ? new Dictionary<string, string>(n.Properties) : null,
                Inputs = n.InputValues.Count > 0 ? n.InputValues.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.X, kv.Value.Y, kv.Value.Z, kv.Value.W }) : null,
            });
        foreach (var l in g.Links) dto.Links.Add(new LinkDto { From = l.FromNode, FromPort = l.FromPort, To = l.ToNode, ToPort = l.ToPort });
        var options = new JsonSerializerOptions(ShaderGraphJsonContext.Default.Options) { WriteIndented = indented };
        return JsonSerializer.Serialize(dto, new ShaderGraphJsonContext(options).GraphDto);
    }

    /// <summary>Parses a graph. Unknown node kinds are kept (validation reports them) so newer files still open.</summary>
    public static ShaderGraph Deserialize(string json)
    {
        var dto = JsonSerializer.Deserialize(json, ShaderGraphJsonContext.Default.GraphDto) ?? throw new JsonException("Empty shader graph document.");
        if (dto.Version > CurrentVersion) throw new JsonException($"Shader graph version {dto.Version} is newer than this library ({CurrentVersion}).");
        var g = new ShaderGraph(dto.Name) { Description = dto.Description };
        foreach (var n in dto.Nodes)
        {
            var node = g.AddWithId(n.Id, n.Kind, new Vector2(n.X, n.Y));
            if (n.Props != null) foreach (var (k, v) in n.Props) node.Properties[k] = v;
            if (n.Inputs != null)
                foreach (var (k, v) in n.Inputs)
                    node.InputValues[k] = new Vector4(v.Length > 0 ? v[0] : 0, v.Length > 1 ? v[1] : 0, v.Length > 2 ? v[2] : 0, v.Length > 3 ? v[3] : 0);
        }
        foreach (var l in dto.Links) g.Connect(l.From, l.FromPort, l.To, l.ToPort);
        return g;
    }

    public static ShaderGraph Load(string path) => Deserialize(File.ReadAllText(path));

    public static void Save(ShaderGraph g, string path) => File.WriteAllText(path, Serialize(g));
}
