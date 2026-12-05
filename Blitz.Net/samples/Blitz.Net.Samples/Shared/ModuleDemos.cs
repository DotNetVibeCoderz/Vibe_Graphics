namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Registers the demos built on the optional modules. Each module group implements its own partial
/// method in its own file (Demos/*Registration.cs), so groups can be added without touching each other.
/// </summary>
public static partial class ModuleDemos
{
    public static void Register()
    {
        RegisterPhysics();
        RegisterAudioAndNetworking();
        RegisterAi();
        RegisterGpu();
        RegisterImporters();
        RegisterOnlineServices();
        RegisterVisualScripting();
        RegisterModding();
        RegisterAiContent();
        RegisterMobile();
    }

    static partial void RegisterPhysics();
    static partial void RegisterAudioAndNetworking();
    static partial void RegisterAi();
    static partial void RegisterGpu();
    static partial void RegisterImporters();
    static partial void RegisterOnlineServices();
    static partial void RegisterVisualScripting();
    static partial void RegisterModding();
    static partial void RegisterAiContent();
    static partial void RegisterMobile();
}
