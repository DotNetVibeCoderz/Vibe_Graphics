using Blitz.Net.Graphics;

namespace Blitz.Net.Cli;

/// <summary><c>blitz atlas pack|grid</c>: build sprite atlases offline so games load one texture.</summary>
internal static class Atlas
{
    public static int Execute(string[] args)
    {
        if (args.Length == 0)
            throw new CliException("Usage: blitz atlas <pack|grid> ...  (see blitz --help)");
        return args[0] switch
        {
            "pack" => Pack(args[1..]),
            "grid" => Grid(args[1..]),
            _ => throw new CliException($"Unknown atlas command '{args[0]}'. Use 'pack' or 'grid'."),
        };
    }

    private static int Pack(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith('-'))
            throw new CliException("Usage: blitz atlas pack <dir> -o <atlas.png> [--padding <n>] [--max <size>]");

        string dir = args[0];
        if (!Directory.Exists(dir))
            throw new CliException($"Folder '{dir}' does not exist.");

        string output = Cli.Opt(args, "-o") ?? Path.Combine(dir, "atlas.png");
        var packer = new AtlasPacker
        {
            Padding = Cli.IntOpt(args, "--padding", 1),
            MaxSize = Cli.IntOpt(args, "--max", 4096),
        };

        var files = Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories)
            .Where(f => !Path.GetFullPath(f).Equals(Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
            throw new CliException($"No PNG files found in '{dir}'.");

        foreach (var file in files)
        {
            // Region names are the relative path without extension, using '/' on every OS.
            string name = Path.ChangeExtension(Path.GetRelativePath(dir, file), null).Replace(Path.DirectorySeparatorChar, '/');
            packer.Add(name, Texture2D.LoadPng(file));
        }

        TextureAtlas atlas;
        try { atlas = packer.Pack(); }
        catch (InvalidOperationException ex) { throw new CliException($"{ex.Message} Try a larger --max or smaller images."); }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        atlas.Texture.SavePng(output);
        string json = Path.ChangeExtension(output, ".json");
        File.WriteAllText(json, atlas.ToJson());

        Out.Ok($"Packed {files.Length} images into {atlas.Texture.Width}×{atlas.Texture.Height}: {output} + {Path.GetFileName(json)}");
        return 0;
    }

    private static int Grid(string[] args)
    {
        if (args.Length < 3)
            throw new CliException("Usage: blitz atlas grid <sheet.png> <cellW> <cellH> [-o <atlas.json>] [--prefix <name>]");
        if (!int.TryParse(args[1], out int w) || !int.TryParse(args[2], out int h) || w <= 0 || h <= 0)
            throw new CliException("Cell width and height must be positive whole numbers.");

        var sheet = Texture2D.LoadPng(args[0]);
        string prefix = Cli.Opt(args, "--prefix") ?? "frame";
        var atlas = TextureAtlas.FromGrid(sheet, w, h, prefix,
            Cli.IntOpt(args, "--spacing", 0), Cli.IntOpt(args, "--margin", 0));
        string output = Cli.Opt(args, "-o") ?? Path.ChangeExtension(args[0], ".json");
        File.WriteAllText(output, atlas.ToJson());
        Out.Ok($"Sliced {atlas.Regions.Count} regions ({prefix}0…) into {output}");
        return 0;
    }
}
