extern alias engine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using family;
using FamilyTimeMP;
using GAT;
using UnityEngine;

/// <summary>
/// A second player for testing by hand. It joins the game on this computer, walks after the host and does what the
/// host writes in the chat. The same words, and "say ...", work through say.txt in FTMP_SYNC. "help" lists them.
/// </summary>
public sealed partial class PilotMod
{
    private const string Orders = "follow, stay, hunt, chicken, mama, cheer, wave, point, sit, build, dig, take, give, sleep, awake";
    private readonly Queue<string> _orders = new Queue<string>();
    private bool _follows = true, _sleepy = true, _slept;
    private float _nextLook, _hostInBedSince = -1f, _raisedAt = -99f;

    private void FriendLog(string line) { string p = Path.Combine(_folder, "friend.log"); File.WriteAllText(p, (File.Exists(p) ? File.ReadAllText(p) : "") + DateTime.Now.ToString("HH:mm:ss") + " " + line + "\n"); }
    private void Say(string text) { S.SendChat(text); }

    private void FriendSetup()
    {
        Plugin.Instance.Config.Port = Protocol.DefaultPort;
        Plugin.Instance.Config.Password = "";
        Plugin.Instance.Config.PlayerName = "Buddy";
        S.Ended += delegate (string reason) { FriendLog("ended: " + reason); };
        MultiplayerApi.ChatReceived += delegate (PlayerInfo p, string text)
        {
            FriendLog(p.Name + ": " + text);
            if (!p.IsLocal) _orders.Enqueue(text.ToLowerInvariant());
        };
    }

    private IEnumerator Friend()
    {
        yield return Until("!game reached the menu", 90, delegate { return InMenu; });
        bool greeted = false;
        float nextJoin = 0f;
        while (!Seen("quit"))
        {
            if (S.State != SessionState.InWorld || !GameAccess.IsPlaying)
            {
                greeted = false;
                string error;
                if (S.State == SessionState.Offline && InMenu && Time.realtimeSinceStartup > nextJoin)
                {
                    nextJoin = Time.realtimeSinceStartup + 4f;
                    S.Join("127.0.0.1:" + Protocol.DefaultPort, 0, "", out error);
                }
                yield return null;
                continue;
            }
            if (!greeted)
            {
                greeted = true;
                FriendLog("in the world. " + Census());
                yield return Pause(2f);
                Say("Hi! I follow you. Write what I should do: " + Orders);
            }
            string file = Path.Combine(_folder, "say.txt");
            if (Time.realtimeSinceStartup > _nextLook)
            {
                _nextLook = Time.realtimeSinceStartup + 0.5f;
                if (File.Exists(file))
                {
                    foreach (string line in File.ReadAllLines(file)) _orders.Enqueue(line);
                    File.Delete(file);
                }
            }
            RemotePlayer host = S.People.Find(Protocol.HostId);
            if (host != null && host.Visible)
            {
                if (!S.People.Night.InBed) Walk(host);
                HighFiveBack(host);
                if (!host.InBed) _hostInBedSince = -1f;
                else if (_hostInBedSince < 0f) _hostInBedSince = Time.realtimeSinceStartup;
                // The host waits a moment first, to show that the night does not start with one player.
                if (_sleepy && !S.People.Night.InBed && _hostInBedSince > 0f && Time.realtimeSinceStartup - _hostInBedSince > 8f) _orders.Enqueue("sleep");
            }
            if (S.People.Night.InBed) _slept = true;
            else if (_slept) { _slept = false; Say("I am up."); }
            if (_orders.Count > 0)
            {
                string order = _orders.Dequeue();
                if (order.Contains("sleep") && !S.People.Night.InBed)
                {
                    Say("Going to bed.");
                    yield return GoToBed("friend in bed");
                }
                else
                {
                    try { Obey(order, host); }
                    catch (Exception ex) { FriendLog("ERROR " + order + ": " + ex); }
                }
            }
            yield return null;
        }
    }

    private void Walk(RemotePlayer host)
    {
        PlayerController player = World.playerController;
        Vector3 goal = host.Position, way = goal - Me;
        way.y = 0f;
        float far = way.magnitude, step = Mathf.Min(Time.deltaTime, 0.05f) * (far > 8f ? 7f : 3.2f);
        if (!_follows || far < 2.5f) return;
        if (far > 60f) { S.TeleportLocalPlayer(host.Position + new Vector3(2f, 0.2f, 0f)); return; }
        Vector3 next = Me + way.normalized * step;
        float ground = World.heightfield.GetWorldHeight(next.x, next.z);
        next.y = Mathf.Max(ground, Mathf.MoveTowards(Me.y, Mathf.Max(ground, host.Position.y), step * 1.5f));
        player.TeleportTo(next, way.normalized);
    }

    private void HighFiveBack(RemotePlayer host)
    {
        if (host.Emote != FamilyTimeMP.PlayerSync.RaiseHand || Time.realtimeSinceStartup - _raisedAt < 4f || Flat(host.Position, Me) > 4f) return;
        _raisedAt = Time.realtimeSinceStartup;
        S.Send(Protocol.HostId, Protocol.Packet(PacketType.Interact).Int(Protocol.HostId).Int(0).ToArray());
    }

    private void Obey(string order, RemotePlayer host)
    {
        FriendLog("order: " + order);
        if (order.StartsWith("say ")) { Say(order.Substring(4)); return; }
        Vector3 beside = Me + new Vector3(2f, 0.5f, 0f);
        if (order.Contains("names")) { string all = ""; foreach (GATTemplateEntry e in World.gat.GetTemplateEntries()) all += (e.template == null ? "-" : e.template.name) + ", "; FriendLog(all); }
        else if (order.Contains("help")) Say(Orders);
        else if (order.Contains("awake")) { _sleepy = false; if (S.People.Night.InBed) S.TeleportLocalPlayer(Me + new Vector3(3f, 0f, 0f)); Say("I stay awake. Write sleep when you want the night."); }
        else if (order.Contains("follow") || order.Contains("come")) { _follows = true; Say("Coming."); }
        else if (order.Contains("stay") || order.Contains("stop")) { _follows = false; Say("I wait here."); }
        else if (order.Contains("hunt") || order.Contains("kill") || order.Contains("attack")) Hunt();
        else if (order.Contains("chicken"))
        {
            World.gat.CreateInstance(Matrix4x4.TRS(beside, Quaternion.identity, Vector3.one), Chicken(), null);
            Say("A chicken, next to me. Do you see it?");
        }
        else if (order.Contains("mama"))
        {
            Say(GameAccess.PlaceMama(Mama, Me + new Vector3(1.5f, 0.2f, 1.5f), Vector3.back) ? "My Wolf Mama is next to me and cheers." : "My Wolf Mama is not ready.");
            Mama.PlayAnimation("standing_cheer1", BodyState.STANDING);
        }
        else if (order.Contains("cheer") || order.Contains("dance")) S.People.StartEmote(FamilyTimeMP.PlayerSync.Cheer);
        else if (order.Contains("wave") || order.Contains("hi") && order.Length < 4 || order.Contains("hello")) S.People.StartEmote(FamilyTimeMP.PlayerSync.Wave);
        else if (order.Contains("point")) S.People.StartEmote(FamilyTimeMP.PlayerSync.Point);
        else if (order.Contains("sit")) { _follows = false; S.People.StartEmote(FamilyTimeMP.PlayerSync.Sit); }
        else if (order.Contains("build")) Say(World.buildPartManager.CreateBuildPart(FindPart(false), CellAt(2, 1, 2), BuildPart.Rotation.R_0) ? "I built a part." : "No room to build here.");
        else if (order.Contains("dig"))
        {
            int x = Mathf.FloorToInt(Me.x) + 2, z = Mathf.FloorToInt(Me.z);
            World.heightfield.SetRawHeight(x, z, (byte)(World.heightfield.GetRawHeight(x, z) - 1));
            Say("I dug a hole next to me.");
        }
        else if (order.Contains("take") || order.Contains("grab"))
        {
            RigidTransform near = Nearest(Me);
            Say(near != null && Vector3.Distance(near.position, Me) < 12f && !near.IsCarried && Hand("GrabRigidImmediately", near) != null ? "I have it. Write give to get it." : "Nothing to take near me.");
        }
        else if (order.Contains("give"))
        {
            int item = S.Items.IdInHand();
            if (item == 0) Say("My hands are empty.");
            else S.Send(Protocol.HostId, Protocol.Packet(PacketType.Interact).Int(Protocol.HostId).Int(item).ToArray());
        }
        else if (order.Contains("drop")) { PlayerController.hand.ReleaseCarriedGAT(); foreach (RigidTransform held in PlayerController.hand.CollectAllCarriedRigids()) { PlayerController.hand.ReleaseCarriedRigid(held); held.SetCarriedState(false); } }
    }

    // The friend's own pups get the order, as from a player's hand.
    private void Hunt()
    {
        int chicken = Chicken();
        Handle prey = chicken < 0 ? Handle.Null : NearestOf(chicken, Me);
        if (prey.isNull || Vector3.Distance(Where(prey), Me) > 30f) { Say("No chicken near me. Write chicken first."); return; }
        Handle pup = OwnPup();
        if (pup.isNull) { Say("I have no pups of my own."); return; }
        World.gat.SetInstanceMatrix(pup, Matrix4x4.TRS(Me + new Vector3(1.5f, 0.5f, 0f), Quaternion.identity, Vector3.one), true, true, true);
        AttackCommandController attack = (AttackCommandController)typeof(CommandService).GetField("_attack", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(World.commandService);
        attack.BeginContinuousSelection(prey, Where(prey));
        attack.StopContinuousSelection();
        Say("My pup hunts the chicken.");
    }
}
