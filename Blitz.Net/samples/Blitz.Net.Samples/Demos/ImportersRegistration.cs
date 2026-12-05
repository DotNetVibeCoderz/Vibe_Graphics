using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>Registers the demos for Blitz.Net.Importers and Blitz.Net.Audio.Codecs.</summary>
public static partial class ModuleDemos
{
    static partial void RegisterImporters()
    {
        DemoCatalog.Register(new DemoInfo("importers", "World", "Content Importers", "Importer Konten",
            "Real asset files, imported: a Tiled level (.tmj with an external tileset, image layers and object spawns), an Aseprite character played from its tags, a Spine knight and a DragonBones owl-bot on the shared rig runtime, and OGG music streamed through a ring buffer.",
            "File aset sungguhan yang diimpor: level Tiled (.tmj dengan tileset eksternal, image layer, dan spawn dari object layer), karakter Aseprite yang diputar dari tag-nya, ksatria Spine dan owl-bot DragonBones di runtime rig yang sama, serta musik OGG yang di-stream lewat ring buffer.",
            "1-5: focus (Tiled, Aseprite, Spine, DragonBones, OGG) · Space: next animation · S: knight skin · M: music · D: debug shapes and bones",
            "1-5: fokus (Tiled, Aseprite, Spine, DragonBones, OGG) · Space: animasi berikutnya · S: skin ksatria · M: musik · D: bentuk debug dan tulang",
            "ImportersDemo.cs", ["Tiled .tmj/.tmx", "Aseprite", "Spine 4.x", "DragonBones 5.x", "OGG/MP3 streaming"],
            () => new ImportersDemo(), RunsInBrowser: true));
    }
}
