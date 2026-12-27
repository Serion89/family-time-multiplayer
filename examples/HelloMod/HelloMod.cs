using FamilyTimeMP;
using UnityEngine;

/// <summary>
/// Example mod: type /wave in the chat and everyone sees it. Shows events, messages, settings and host checks.
/// Copy HelloMod.dll to FamilyTime_Data/Multiplayer/Mods to try it.
/// </summary>
public sealed class HelloMod : IMultiplayerMod
{
    public string Id { get { return "example.hello"; } }
    public string Version { get { return "1.0.0"; } }
    public bool RequiredForEveryone { get { return false; } }

    private string _greeting;

    public void OnLoad()
    {
        // Stored in config.ini as [example.hello] greeting = ...
        _greeting = MultiplayerApi.GetSetting(Id, "greeting", "waves hello!");
        MultiplayerApi.PlayerJoined += delegate (PlayerInfo player) { MultiplayerApi.ShowMessage("Say hi to " + player.Name + "."); };
        MultiplayerApi.ChatFilter += OnChat;
        MultiplayerApi.OnMessage(Id, OnMessage);
    }

    public void OnUpdate() { }

    // Runs on the host for every chat message. Returning false keeps the text out of the chat.
    private bool OnChat(PlayerInfo sender, string text)
    {
        if (text != "/wave") return true;
        ByteWriter message = new ByteWriter().String(sender.Name).String(_greeting);
        MultiplayerApi.Send(Id, message);
        MultiplayerApi.ShowMessage(sender.Name + " " + _greeting);
        return false;
    }

    private void OnMessage(int sender, ByteReader message)
    {
        // Guests only trust the host here.
        if (MultiplayerApi.IsHost) return;
        MultiplayerApi.ShowMessage(message.String() + " " + message.String());
    }
}
