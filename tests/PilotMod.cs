extern alias engine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using family;
using FamilyTimeMP;
using GAT;
using Unity.Mathematics;
using UnityEngine;

/// <summary>Plays one side of the automatic test. tests/run.ps1 starts one game as host and one as guest.</summary>
public sealed class PilotMod : IMultiplayerMod
{
    public string Id { get { return "test.pilot"; } }
    public string Version { get { return "1"; } }
    public bool RequiredForEveryone { get { return true; } }

    private const int Port = 17777;
    private readonly List<string> _chat = new List<string>();
    private readonly List<string> _messages = new List<string>();
    private string _folder, _role, _ended;
    private IEnumerator _script;
    private Func<bool> _wait;
    private string _waitName;
    private float _deadline;
    private int _heightEvents;

    private Session S { get { return Plugin.Instance.Session; } }

    public void OnLoad()
    {
        _role = Environment.GetEnvironmentVariable("FTMP_ROLE") ?? "";
        _folder = Environment.GetEnvironmentVariable("FTMP_SYNC") ?? "";
        if (_role == "" || _folder == "") return;
        Plugin.Instance.Config.Port = _role == "ui" ? Port + 1 : Port;
        Plugin.Instance.Config.Password = "secret";
        Plugin.Instance.Config.WorldName = "Pilot";
        Plugin.Instance.Config.PlayerName = _role.EndsWith("host") ? "Hanna" : _role == "relay-b" ? "Bea" : "Gus";
        MultiplayerApi.ChatReceived += delegate (PlayerInfo p, string text) { _chat.Add(p.Name + ":" + text); };
        MultiplayerApi.OnMessage(Id, delegate (int sender, ByteReader r) { _messages.Add(sender + ":" + r.String()); });
        S.Ended += delegate (string reason) { _ended = reason; };
        _script = _role == "host" ? Host() : _role == "ui" ? Pictures() : _role == "guest" ? Guest() : _role == "load-host" ? Load(true) : _role == "load-guest" ? Load(false) : _role == "relay-host" ? RelayHost() : _role == "relay-a" ? RelayA() : RelayB();
    }

    public void OnUpdate()
    {
        if (_script == null) return;
        if (_role == "ui") Background.KeepRunning(true); // the window has no focus
        if (_wait != null)
        {
            bool alone = !_role.StartsWith("relay") && Seen((_role == "host" ? "guest" : "host") + "_done"); // nothing more will come
            bool ready;
            try { ready = _wait(); }
            catch (Exception ex) { ready = false; Write("ERROR " + _waitName + ": " + ex); _script = null; Finish(); return; }
            if (!ready)
            {
                if (Time.realtimeSinceStartup < _deadline && (!alone || _waitName == "~pause")) return;
                Write("FAIL  timeout: " + _waitName);
                _wait = null;
                if (_waitName.StartsWith("!")) { _script = null; Finish(); return; }
            }
            else { if (!_waitName.StartsWith("~")) Write("ok    " + _waitName.TrimStart('!')); _wait = null; }
        }
        try { if (!_script.MoveNext()) { _script = null; Finish(); } }
        catch (Exception ex) { Write("ERROR " + ex); _script = null; Finish(); }
    }

    private void Finish()
    {
        Write("DONE");
        Signal(_role + "_done");
        engine::UnityEngine.Application.Quit();
    }

    private void Write(string line) { File.WriteAllText(Path.Combine(_folder, _role + ".txt"), ReadOwn() + Time.realtimeSinceStartup.ToString("000.0") + " " + line + "\n"); }
    private string ReadOwn() { string p = Path.Combine(_folder, _role + ".txt"); return File.Exists(p) ? File.ReadAllText(p) : ""; }
    private void Check(string name, bool ok, string detail = "") { Write((ok ? "ok    " : "FAIL  ") + name + (detail == "" ? "" : "  [" + detail + "]")); }

    // "!name" stops the run when it fails, "~name" is a pause and prints nothing.
    private object Until(string name, float seconds, Func<bool> condition)
    {
        _wait = condition; _waitName = name; _deadline = Time.realtimeSinceStartup + seconds;
        return null;
    }
    private object Pause(float seconds) { float end = Time.realtimeSinceStartup + seconds; return Until("~pause", seconds + 1f, delegate { return Time.realtimeSinceStartup >= end; }); }
    private void Signal(string name, string value = "") { string p = Path.Combine(_folder, name + ".sig"); File.WriteAllText(p + "x", value); File.Move(p + "x", p); }
    private bool Seen(string name) { return File.Exists(Path.Combine(_folder, name + ".sig")); }
    private string Value(string name) { return File.ReadAllText(Path.Combine(_folder, name + ".sig")); }

    private static object Hand(string method, object argument)
    {
        return typeof(HandService).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(PlayerController.hand, new object[] { argument });
    }
    private static Handle FirstPup() { return World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex)[0]; }
    private static Vector3 Where(Handle h) { Matrix4x4? m = World.gat.GetInstanceMatrixImmediate(h); return m.HasValue ? (Vector3)m.Value.GetColumn(3) : new Vector3(9999f, 0f, 0f); }
    private static Vector3 Parse(string s) { string[] p = s.Split(','); return new Vector3(Number(p[0]), Number(p[1]), Number(p[2])); }
    private static float Number(string s) { float f; float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f); return f; }
    private static float Flat(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }
    // Uses the menu like a player: through its own fields and buttons.
    private static void Click(string name)
    {
        foreach (UnityEngine.UI.Button b in PauseMenuBook.ActiveInstance.GetComponentsInChildren<UnityEngine.UI.Button>(false))
            if (b.name == name && b.enabled && b.interactable) { b.onClick.Invoke(); return; }
        throw new InvalidOperationException("No button called " + name);
    }
    private static void Type(string hint, string text)
    {
        foreach (TMPro.TMP_InputField f in PauseMenuBook.ActiveInstance.GetComponentsInChildren<TMPro.TMP_InputField>(false))
            if (f.name == hint) { f.text = text; return; }
        throw new InvalidOperationException("No field called " + hint);
    }
    private static bool HudShows(string text)
    {
        ICollection lines = (ICollection)typeof(Hud).GetField("_lines", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(Plugin.Instance.Hud);
        foreach (object line in lines) if (((string)line.GetType().GetField("Text").GetValue(line)).Contains(text)) return true;
        return false;
    }
    private int GuestId { get { foreach (PlayerInfo p in S.Players.Values) if (!p.IsLocal) return p.Id; return 0; } }
    private static bool InMenu { get { return GameSession.Instance != null && (GameSession.Instance.State == GameSessionState.Title || GameSession.Instance.State == GameSessionState.Menu) && !GameAccess.IsSerializerBusy; } }
    private static Vector3 Me { get { return World.playerController.CachedInstancePosition; } }

    private static int PlacedParts()
    {
        return ((ICollection)typeof(BuildPartManager).GetMethod("GetPlacedParts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Invoke(World.buildPartManager, null)).Count;
    }
    private static RigidTransform Spawn(int prefab, Vector3 offset)
    {
        RigidTransformDefinition d;
        World.rigidTransformManager.TryGetPrefab(prefab, out d);
        return World.rigidTransformManager.Spawn(d, Me + offset, Quaternion.identity);
    }
    private static int FindPart(bool withRigid)
    {
        IReadOnlyList<BuildPart> t = World.buildPartManager.BuildPartTemplates;
        for (int i = 0; i < t.Count; i++) if (t[i] != null && (t[i].rigidTransformPrefab != null) == withRigid && t[i].spawnTemplate == null && !t[i].alignToTerrain) return i;
        return -1;
    }
    private static Vector3Int CellAt(int dx, int dy, int dz) { return new Vector3Int(Mathf.FloorToInt(Me.x) + dx, Mathf.FloorToInt(Me.y) + dy, Mathf.FloorToInt(Me.z) + dz); }
    private void WatchHeights() { _heightEvents = 0; World.heightfield.OnHeightfieldPointModified += delegate (int2 c, byte h) { _heightEvents++; }; }
    private static int Prop(int x, int z, Action<int> done)
    {
        World.propChunkManager.GetPropCollisionInstances(new List<uint> { Cell.Pack(new Vector3Int(x, 0, z)) }, delegate (PropChunkManager.PropCollisionInstance[] r) { done(r.Length == 0 ? 0 : r[0].typeIndex); }, true);
        return 0;
    }
    private static string Vec(Vector3 v) { return v.x + "," + v.y + "," + v.z; }

    // A big existing save (PilotSave.family in the host's Sessions folder): prints costs instead of checking behavior.
    private IEnumerator Load(bool host)
    {
        string error;
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        if (host) S.Host(WorldSource.Saved, "PilotSave", out error);
        else
        {
            yield return Until("~", 60, delegate { return Seen("host_ready"); });
            S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        }
        float started = Time.realtimeSinceStartup;
        yield return Until("!in the world", 60, delegate { return S.State == SessionState.InWorld; });
        Write("      entering took " + (Time.realtimeSinceStartup - started).ToString("0.0") + " s");
        if (host)
        {
            yield return Pause(3f);
            Signal("host_ready");
            float worst = 0f;
            string slow = "";
            yield return Until("guest entered", 60, delegate
            {
                float ms = Time.unscaledDeltaTime * 1000f;
                if (ms > 60f) slow += " " + ms.ToString("0") + (S.Transfer.IsBusy ? "s" : "");
                worst = Mathf.Max(worst, Time.unscaledDeltaTime);
                return Seen("in");
            });
            Write("      frames over 60 ms (s = while saving or sending):" + slow);
            Write("      longest frame on the host while the guest joined: " + (worst * 1000f).ToString("0") + " ms");
        }
        else Signal("in");
        yield return Pause(4f);
        int frames = 0;
        long sent = TcpTransport.SentBytes;
        float measured = Time.realtimeSinceStartup;
        float cost = 0f, peak = 0f, time = 0f, until = Time.realtimeSinceStartup + 10f;
        yield return Until("~measure", 20, delegate
        {
            frames++; time += Time.unscaledDeltaTime; cost += Plugin.Instance.FrameCost; peak = Mathf.Max(peak, Plugin.Instance.FrameCost);
            return Time.realtimeSinceStartup > until;
        });
        Write("      " + (frames / time).ToString("0") + " fps, mod " + (cost / frames).ToString("0.000") + " ms per frame, peak " + peak.ToString("0.0") + " ms");
        Write("      sends " + ((TcpTransport.SentBytes - sent) / 1024f / (Time.realtimeSinceStartup - measured)).ToString("0.0") + " KB per second");
        int alive = World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex).Length;
        Write("      items " + S.Items.Count + "/" + World.rigidTransformManager.Count + ", pups " + S.Creatures.Count + " (" + alive + " in view), parts " + PlacedParts()
            + ", pup error " + S.Creatures.AverageError().ToString("0.00") + " m, queue " + S.QueuedBytes(host ? GuestId : 1) + " B");
        Signal(host ? "h_end" : "g_end");
        yield return Until("~", 20, delegate { return Seen("h_end") && Seen("g_end"); });
    }

    // Three players: what one guest does must reach the other one through the host.
    private IEnumerator RelayHost()
    {
        string error;
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        S.Host(WorldSource.New, "", out error);
        yield return Until("!host is in the world", 90, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(1f);
        Spawn(1, new Vector3(0f, 2f, 3f));
        Signal("host_ready");
        yield return Until("!both guests are in the world", 60, delegate { return Seen("a_in") && Seen("b_in"); });
        yield return Until("~", 40, delegate { return Seen("b_checked"); });
        Plugin.Instance.Config.GuestsCanBuild = false;
        Signal("no_building");
        yield return Until("guest who may not build is undone", 15, delegate { return Seen("a_undone"); });
        yield return Until("other guest keeps playing after a drop", 30, delegate { return Seen("b_saw_drop"); });
        Check("host has two players left", S.Players.Count == 2, S.Players.Count.ToString());
        S.Leave();
        yield return Pause(1f);
    }

    private IEnumerator Enter()
    {
        string error;
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        yield return Until("~", 90, delegate { return Seen("host_ready"); });
        S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        yield return Until("!in the world", 60, delegate { return S.State == SessionState.InWorld; });
        Signal(_role == "relay-a" ? "a_in" : "b_in");
        yield return Until("sees both others", 20, delegate { int n = 0; foreach (RemotePlayer r in S.People.Remotes) if (r.Visible) n++; return n == 2; });
        yield return Until("~", 30, delegate { return Seen("a_in") && Seen("b_in"); });
    }

    private IEnumerator RelayA()
    {
        IEnumerator enter = Enter();
        while (enter.MoveNext()) yield return null;
        RigidTransform item = Spawn(2, new Vector3(1f, 1.5f, 0f));
        int part = FindPart(false), hx = Mathf.FloorToInt(Me.x) + 10, hz = Mathf.FloorToInt(Me.z) + 4;
        Vector3Int cell = CellAt(5, 3, -5);
        World.buildPartManager.CreateBuildPart(part, cell, BuildPart.Rotation.R_0);
        byte height = (byte)(World.heightfield.GetRawHeight(hx, hz) + 3);
        World.heightfield.SetRawHeight(hx, hz, height);
        yield return Pause(1f);
        Hand("GrabRigidImmediately", item);
        S.SendChat("hi all");
        yield return Pause(1f);
        Signal("a_acted", S.Items.Count + "|" + part + "|" + cell.x + "|" + cell.y + "|" + cell.z + "|" + hx + "|" + hz + "|" + height);
        yield return Until("~", 30, delegate { return Seen("no_building"); });
        yield return Pause(0.5f);
        Vector3Int denied = CellAt(-5, 3, 5);
        World.buildPartManager.CreateBuildPart(part, denied, BuildPart.Rotation.R_0);
        yield return Until("forbidden part is removed again", 8, delegate { return !World.buildPartManager.IsBuildPartPlaced(World.buildPartManager.BuildPartTemplates[part], denied, BuildPart.Rotation.R_0); });
        byte old = World.heightfield.GetRawHeight(hx + 2, hz);
        World.heightfield.SetRawHeight(hx + 2, hz, (byte)(old + 4));
        yield return Pause(0.05f);
        yield return Until("forbidden digging is undone", 8, delegate { return World.heightfield.GetRawHeight(hx + 2, hz) == old; });
        Signal("a_undone");
        yield return Pause(0.5f);
        // The item is still in our hand. No goodbye: the process just ends.
        Write("DONE");
        engine::UnityEngine.Application.Quit();
        yield return Pause(30f);
    }

    private IEnumerator RelayB()
    {
        IEnumerator enter = Enter();
        while (enter.MoveNext()) yield return null;
        yield return Until("~", 30, delegate { return Seen("a_acted"); });
        string[] a = Value("a_acted").Split('|');
        yield return Until("item of the other guest arrives", 8, delegate { return S.Items.Count.ToString() == a[0]; });
        yield return Until("part of the other guest arrives", 8, delegate
        {
            return World.buildPartManager.IsBuildPartPlaced(World.buildPartManager.BuildPartTemplates[int.Parse(a[1])], new Vector3Int(int.Parse(a[2]), int.Parse(a[3]), int.Parse(a[4])), BuildPart.Rotation.R_0);
        });
        yield return Until("terrain edit of the other guest arrives", 8, delegate { return World.heightfield.GetRawHeight(int.Parse(a[5]), int.Parse(a[6])).ToString() == a[7]; });
        yield return Until("item in the other guest's hand is held", 8, delegate { return Held() == 1; });
        yield return Until("chat of the other guest arrives", 8, delegate { return _chat.Contains("Gus:hi all"); });
        Signal("b_checked");
        yield return Until("other guest drops out", 40, delegate { return S.Players.Count == 2; });
        yield return Until("its item falls to the ground", 8, delegate { return Held() == 0; });
        Signal("b_saw_drop");
        yield return Until("host closing is announced", 20, delegate { return _ended == "The host closed the world."; });
    }

    private static int Held()
    {
        int held = 0;
        for (int i = 0; i < World.rigidTransformManager.Count; i++) { RigidTransform b; if (World.rigidTransformManager.TryGetManagedRigid(i, out b) && b.IsCarried) held++; }
        return held;
    }

    // Shows every page and the player model for tests/pictures.ps1, which takes the screenshots.
    private IEnumerator Pictures()
    {
        string error;
        Menu menu = Plugin.Instance.Menu;
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        yield return Pause(1f);
        GameSession.Instance.BeginFromTitle();
        yield return Pause(2.2f);
        Signal("shot_book");
        yield return Pause(1f);
        menu.Toggle();
        Check("the key opens the page", menu.IsOpen);
        yield return Pause(1f);
        Signal("shot_multiplayer");
        yield return Pause(1f);
        System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(Menu).GetField("_showsYou", any).SetValue(menu, true);
        yield return Pause(1f);
        Signal("shot_you");
        yield return Pause(1f);
        S.Host(WorldSource.New, "", out error);
        yield return Pause(0.3f);
        yield return Until("!host is in the world", 90, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(2f);
        PlayerInfo friend = new PlayerInfo { Id = 9, Name = "Gus", Color = ModConfig.Presets[0], IsInWorld = true, Ping = 23 };
        S.Players[9] = friend;
        S.Players[10] = new PlayerInfo { Id = 10, Name = "Mira", Color = ModConfig.Presets[5], Ping = 48 };
        menu.Toggle();
        yield return Pause(2f);
        Signal("shot_session");
        yield return Pause(1f);
        menu.Toggle();
        yield return Pause(1.2f);
        Check("the key closes the book", !menu.IsOpen && !PlayerController.showCursor.value);

        // Look away from Wolf Mama.
        Vector3 forward = Quaternion.Euler(0f, GameAccess.Yaw(World.playerController) + 180f, 0f) * Vector3.forward;
        World.playerController.TeleportTo(Me, forward);
        yield return Pause(0.5f);
        string[] poses = { "front", "side", "back", "walk", "crouch", "carry" };
        float[] turns = { 180f, 90f, 0f, 125f, 215f, 215f };
        float baseYaw = Quaternion.LookRotation(forward).eulerAngles.y;
        for (int pose = 0; pose < poses.Length; pose++)
        {
            Vector3 spot = Me + forward * 1.9f, across = Quaternion.Euler(0f, baseYaw + turns[pose], 0f) * Vector3.forward;
            for (int i = 0; i < 24; i++)
            {
                Vector3 at = poses[pose] == "walk" ? spot + forward * 0.8f + across * ((i - 14) * 0.17f) : spot;
                at.y = World.heightfield.GetWorldHeight(at.x, at.z);
                int flags = poses[pose] == "crouch" ? 1 : poses[pose] == "carry" ? 4 : 0;
                S.People.Handle(PacketType.PlayerState, 9, new ByteReader(new ByteWriter().Vector3(at).Float(baseYaw + turns[pose]).Float(0f).Byte((byte)flags).ToArray()));
                if (i == 14) Signal("shot_" + poses[pose]);
                if (i == 4 && pose == 5) { Plugin.Instance.Hud.AddChat(friend, "Found berries over here!"); Plugin.Instance.Hud.OpenChat(); }
                yield return Pause(0.05f);
            }
        }
    }

    private IEnumerator Host()
    {
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        Plugin.Instance.Menu.Toggle();
        yield return Until("!menu page opens", 10, delegate
        {
            if (!Plugin.Instance.Menu.IsOpen && PauseMenuBook.ActiveInstance != null) Plugin.Instance.Menu.Open();
            return Plugin.Instance.Menu.IsOpen;
        });
        Click("Open World");
        Check("the Open World button starts a new world", S.State == SessionState.OpeningWorld);
        yield return Until("!host is in the world", 90, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(3f);
        for (int i = 0; i < 5; i++) Spawn(i, new Vector3(i - 2f, 2f, 3f));
        // Creates and removes shift the save order of items, which must not mix up their ids.
        World.rigidTransformManager.Delete(Spawn(1, new Vector3(0f, 3f, 5f)));
        int part = FindPart(false);
        Vector3Int cell = CellAt(6, 2, 6);
        Check("host builds a part", World.buildPartManager.CreateBuildPart(part, cell, BuildPart.Rotation.R_0));
        Signal("host_ready");
        // A change while the guest downloads must arrive, too.
        yield return Until("~", 60, delegate { return S.HasGuests && S.Transfer.IsBusy; });
        Spawn(2, new Vector3(-3f, 2f, -3f));
        yield return Until("!guest entered the world", 90, delegate { return Seen("guest_in"); });
        yield return Pause(2f);
        Signal("host_counts", S.Items.Count + "|" + World.rigidTransformManager.Count + "|" + PlacedParts() + "|" + S.Creatures.Count + "|" + World.dayManager.Day);

        // Guest changes
        yield return Until("guest item arrives", 15, delegate { return Seen("guest_item") && S.Items.Count == int.Parse(Value("guest_item")); });
        yield return Until("guest removes an item", 15, delegate { return Seen("guest_item_gone") && S.Items.Count == int.Parse(Value("guest_item_gone")); });
        yield return Until("~", 15, delegate { return Seen("guest_built"); });
        string[] g = Value("guest_built").Split('|');
        BuildPart template = World.buildPartManager.BuildPartTemplates[int.Parse(g[0])];
        Vector3Int at = new Vector3Int(int.Parse(g[1]), int.Parse(g[2]), int.Parse(g[3]));
        yield return Until("guest part arrives", 10, delegate { return World.buildPartManager.IsBuildPartPlaced(template, at, BuildPart.Rotation.R_90); });
        yield return Until("guest terrain edit arrives", 10, delegate { return World.heightfield.GetRawHeight(int.Parse(g[4]), int.Parse(g[5])) == int.Parse(g[6]); });
        WatchHeights();
        yield return Pause(2f);
        Check("terrain edits do not echo", _heightEvents == 0, _heightEvents + " events");
        int prop = -1;
        yield return Until("guest prop arrives", 10, delegate { Prop(int.Parse(g[7]), int.Parse(g[8]), delegate (int t) { prop = t; }); return prop == int.Parse(g[9]); });
        Check("guest position is known", Vector3.Distance(S.Players[GuestId].Position, Me) < 60f, Vec(S.Players[GuestId].Position) + " vs " + Vec(Me));

        // Host changes
        int planTemplate = FindPart(false);
        Vector3Int planCell = CellAt(-8, 3, 8);
        World.buildPlanManager.CreateBuildPlan(planTemplate, planCell, BuildPart.Rotation.R_0, 1f);
        int px = Mathf.FloorToInt(Me.x) + 9, pz = Mathf.FloorToInt(Me.z) - 9;
        World.propChunkManager.AddProp(new uint2((uint)px, (uint)pz), World.propChunkManager.PropMeshes[0]);
        Signal("host_plan", planTemplate + "|" + planCell.x + "|" + planCell.y + "|" + planCell.z + "|" + px + "|" + pz);
        yield return Until("~", 15, delegate { return Seen("guest_saw_plan"); });
        int before = PlacedParts();
        BuildPlanManager.BuildPlan plan = GameAccess.FindPlan(planTemplate, planCell, BuildPart.Rotation.R_0);
        Check("host completes the plan", plan != null && World.buildPlanManager.CompleteBuildPlan(plan));
        Signal("host_plan_done", (before + 1).ToString());

        // Item in the host's hand
        RigidTransform held = Spawn(3, new Vector3(0f, 1.2f, 1f));
        yield return Pause(1f);
        Hand("GrabRigidImmediately", held);
        yield return Pause(1f);
        Check("host holds an item", PlayerController.hand.CollectAllCarriedRigids().Count == 1);
        Signal("host_holds", Vec(held.position));
        yield return Until("~", 15, delegate { return Seen("guest_saw_hold"); });
        PlayerController.hand.ReleaseCarriedRigid(held);
        held.SetCarriedState(false);

        // Pups
        yield return Until("guest pup arrives", 15, delegate { return Seen("guest_pup") && S.Creatures.Count == int.Parse(Value("guest_pup")); });
        Handle[] pups = World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex);
        World.gat.DeleteInstance(pups[pups.Length - 1]);
        yield return Pause(1f);
        Signal("host_pup_gone", S.Creatures.Count.ToString());
        // Handles are equal on both sides for pups from the snapshot.
        Handle pup = FirstPup();
        World.gat.SetInstanceMatrix(pup, Matrix4x4.TRS(Me + new Vector3(12f, 1f, 0f), Quaternion.identity, Vector3.one), true, true, true);
        yield return Pause(2f);
        Signal("host_pup_moved", pup.stableIndex + "|" + Vec(Where(pup)));
        yield return Until("~", 20, delegate { return Seen("guest_carries_pup"); });
        yield return Pause(1.5f);
        Vector3 guestAt = S.Players[GuestId].Position;
        Check("pup carried by the guest follows on the host", Flat(Where(pup), guestAt) < 3f && Flat(guestAt, Me) > 10f, Vec(Where(pup)) + " guest " + Vec(guestAt));
        Signal("host_saw_pup");

        // Both grab the same item. The host has it first.
        RigidTransform wanted = Spawn(4, new Vector3(0f, 1.2f, 1f));
        yield return Pause(1f);
        Signal("grab_now", Vec(wanted.position));
        Hand("GrabRigidImmediately", wanted);
        yield return Pause(2.5f);
        Check("host keeps the contested item", PlayerController.hand.CollectAllCarriedRigids().Contains(wanted));
        PlayerController.hand.ReleaseCarriedRigid(wanted);
        wanted.SetCarriedState(false);

        // Chat, mods
        S.SendChat("hello <b>guest</b>");
        MultiplayerApi.Send(Id, new ByteWriter().String("from host"));
        yield return Until("chat from the guest", 10, delegate { return _chat.Contains("Gus:hi host"); });
        yield return Until("mod message from the guest", 10, delegate { return _messages.Contains(GuestId + ":from guest"); });
        Signal("fuzz_now");
        yield return Until("survives garbage connections", 25, delegate { return Seen("fuzz_done"); });
        Check("guest is still connected", S.Players.Count == 2, S.Players.Count + " players");

        // New day
        yield return Until("~", 10, delegate { return Seen("guest_before_day"); });
        World.dayManager.SetDaytimeTarget(false);
        World.dayManager.PassTime(12f);
        Write("      day is now " + World.dayManager.Day);
        yield return Pause(0.5f);
        Signal("host_day", World.dayManager.Day.ToString());
        yield return Until("guest got the new day", 60, delegate { return Seen("guest_after_day"); });
        Signal("host_counts2", S.Items.Count + "|" + S.Creatures.Count + "|" + PlacedParts());

        // Leave, rejoin, save, close
        yield return Until("guest left", 30, delegate { return Seen("guest_left") && S.Players.Count == 1; });
        bool saved = false;
        S.SaveWorld(delegate (bool ok) { saved = ok; });
        yield return Until("world is saved", 20, delegate { return saved; });
        Signal("host_saved");
        yield return Until("guest is back", 90, delegate { return Seen("guest_back"); });
        S.Leave();
        Check("host keeps playing after closing", GameAccess.IsPlaying && S.State == SessionState.Offline);
        yield return Pause(3f);
        Check("save file exists", File.Exists(Path.Combine(WorldSerializer.GetSessionsFolder(), "MP_Pilot.family")));
        yield return Until("~", 30, delegate { return Seen("guest_done"); });
    }

    private IEnumerator Guest()
    {
        string error;
        yield return Until("!game reached the menu", 60, delegate { return InMenu; });
        yield return Until("!host is ready", 120, delegate { return Seen("host_ready"); });
        Plugin.Instance.Menu.Toggle();
        LanGame seen = null;
        yield return Until("host appears on the network", 15, delegate
        {
            if (!Plugin.Instance.Menu.IsOpen && PauseMenuBook.ActiveInstance != null) Plugin.Instance.Menu.Open();
            foreach (LanGame g in Plugin.Instance.Lan.GetGames()) if (g.WorldName == "Pilot" && g.Port == Port) seen = g;
            return seen != null;
        });
        if (seen != null) Write("      announced as " + seen.Address + ":" + seen.Port);
        S.Join(seen == null ? "127.0.0.1:" + Port : seen.Address + ":" + seen.Port, 0, "wrong", out error);
        yield return Until("wrong password is refused", 15, delegate { return _ended != null; });
        Check("refusal says why", _ended == "Wrong password.", _ended);
        yield return Pause(0.6f);
        Type("100.70.1.2", "127.0.0.1:" + Port);
        Type("if there is one", "secret");
        Click("Join");
        Check("the Join button connects", S.State == SessionState.Connecting);
        yield return Until("!guest is in the world", 90, delegate { return S.State == SessionState.InWorld; });
        Check("game is playing", GameAccess.IsPlaying);
        Check("no guest save is left", !File.Exists(Path.Combine(WorldSerializer.GetSessionsFolder(), "MP_Guest.family")));
        Signal("guest_in");
        yield return Until("~", 15, delegate { return Seen("host_counts"); });
        string[] h = Value("host_counts").Split('|');
        yield return Until("items match", 6, delegate { return S.Items.Count.ToString() == h[0] && World.rigidTransformManager.Count.ToString() == h[1]; });
        Write("      items host " + h[0] + "/" + h[1] + ", guest " + S.Items.Count + "/" + World.rigidTransformManager.Count);
        Check("parts match", PlacedParts().ToString() == h[2], PlacedParts() + " vs " + h[2]);
        Check("pups match", S.Creatures.Count.ToString() == h[3], S.Creatures.Count + " vs " + h[3]);
        Check("day matches", World.dayManager.Day.ToString() == h[4]);
        yield return Until("host body is visible", 5, delegate { RemotePlayer r = S.People.Find(1); return r != null && r.Visible; });

        RigidTransform mine = Spawn(0, new Vector3(2f, 2f, 0f));
        yield return Pause(0.3f);
        Signal("guest_item", S.Items.Count.ToString());
        yield return Pause(2f);
        World.rigidTransformManager.Delete(mine);
        Signal("guest_item_gone", S.Items.Count.ToString());

        int part = FindPart(false);
        Vector3Int cell = CellAt(-6, 2, -6);
        World.buildPartManager.CreateBuildPart(part, cell, BuildPart.Rotation.R_90);
        int hx = Mathf.FloorToInt(Me.x) + 12, hz = Mathf.FloorToInt(Me.z) + 12;
        byte height = (byte)(World.heightfield.GetRawHeight(hx, hz) + 2);
        WatchHeights();
        World.heightfield.SetRawHeight(hx, hz, height);
        World.propChunkManager.AddProp(new uint2((uint)(hx + 3), (uint)hz), World.propChunkManager.PropMeshes[1]);
        Signal("guest_built", part + "|" + cell.x + "|" + cell.y + "|" + cell.z + "|" + hx + "|" + hz + "|" + height + "|" + (hx + 3) + "|" + hz + "|2");
        yield return Pause(2f);
        Check("own terrain edit is applied once", _heightEvents == 1, _heightEvents + " events");

        yield return Until("~", 30, delegate { return Seen("host_plan"); });
        string[] p = Value("host_plan").Split('|');
        Vector3Int planCell = new Vector3Int(int.Parse(p[1]), int.Parse(p[2]), int.Parse(p[3]));
        yield return Until("host plan arrives", 10, delegate { return GameAccess.FindPlan(int.Parse(p[0]), planCell, BuildPart.Rotation.R_0) != null; });
        int prop = -1;
        yield return Until("host prop arrives", 10, delegate { Prop(int.Parse(p[4]), int.Parse(p[5]), delegate (int t) { prop = t; }); return prop == 1; });
        Signal("guest_saw_plan");
        yield return Until("~", 15, delegate { return Seen("host_plan_done"); });
        yield return Until("completed plan becomes one part", 10, delegate { return GameAccess.FindPlan(int.Parse(p[0]), planCell, BuildPart.Rotation.R_0) == null && PlacedParts().ToString() == Value("host_plan_done"); });

        yield return Until("~", 15, delegate { return Seen("host_holds"); });
        yield return Pause(1f);
        int carried = 0;
        for (int i = 0; i < World.rigidTransformManager.Count; i++) { RigidTransform b; if (World.rigidTransformManager.TryGetManagedRigid(i, out b) && b.IsCarried) carried++; }
        Check("item in the host's hand is seen as held", carried == 1, carried + " held");
        Signal("guest_saw_hold");

        int pups = S.Creatures.Count;
        World.gat.CreateInstance(Matrix4x4.TRS(Me + new Vector3(2f, 0.5f, 2f), Quaternion.identity, Vector3.one), World.commandOwnershipService.WorkerTemplateIndex, null);
        yield return Until("own pup is registered", 12, delegate { return S.Creatures.Count == pups + 1; });
        yield return Pause(1.5f);
        Check("own pup is not doubled", World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex).Length == pups + 1,
            World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex).Length + " vs " + (pups + 1));
        Signal("guest_pup", (pups + 1).ToString());
        yield return Until("~", 20, delegate { return Seen("host_pup_gone"); });
        yield return Until("removed pup disappears", 10, delegate { return S.Creatures.Count.ToString() == Value("host_pup_gone"); });
        yield return Until("~", 20, delegate { return Seen("host_pup_moved"); });
        string[] pm = Value("host_pup_moved").Split('|');
        Handle pup = new Handle { stableIndex = (ushort)int.Parse(pm[0]) };
        yield return Until("moved pup follows the host", 8, delegate { return Flat(Where(pup), Parse(pm[1])) < 1.5f; });
        Write("      pup at " + Vec(Where(pup)) + ", host " + pm[1] + ", average " + S.Creatures.AverageError().ToString("0.00") + " m");
        Check("guest picks up a pup", (bool)Hand("GrabHandleImmediately", pup));
        S.TeleportLocalPlayer(Me + new Vector3(0f, 0f, 20f));
        yield return Pause(1f);
        Signal("guest_carries_pup");
        yield return Until("~", 20, delegate { return Seen("host_saw_pup"); });
        PlayerController.hand.ReleaseCarriedGAT();
        yield return Until("~", 20, delegate { return Seen("grab_now"); });
        RigidTransform nearest = null;
        for (int i = 0; i < World.rigidTransformManager.Count; i++)
        {
            RigidTransform b;
            if (World.rigidTransformManager.TryGetManagedRigid(i, out b) && (nearest == null || Vector3.Distance(b.position, Parse(Value("grab_now"))) < Vector3.Distance(nearest.position, Parse(Value("grab_now"))))) nearest = b;
        }
        Hand("GrabRigidImmediately", nearest);
        yield return Pause(1.5f);
        Check("guest loses the contested item", PlayerController.hand.CollectAllCarriedRigids().Count == 0);

        S.SendChat("/wave");
        yield return Until("example mod answers the /wave command", 10, delegate { return HudShows("Gus waves hello!"); });
        Check("example mod hides the command from the chat", !_chat.Contains("Gus:/wave"));
        S.SendChat("hi host");
        MultiplayerApi.Send(Id, new ByteWriter().String("from guest"));
        yield return Until("chat from the host is cleaned", 10, delegate { return _chat.Contains("Hanna:hello \u2039b\u203Aguest\u2039/b\u203A"); });
        yield return Until("mod message from the host", 10, delegate { return _messages.Contains("1:from host"); });
        yield return Until("~", 60, delegate { return Seen("fuzz_done"); });

        Vector3 away = Me + new Vector3(25f, 0f, 10f);
        S.TeleportLocalPlayer(away);
        yield return Pause(1.5f);
        away = Me;
        Signal("guest_before_day");
        yield return Until("~", 30, delegate { return Seen("host_day"); });
        // Read the position until the last moment: on a steep hill players slide.
        yield return Until("new world copy starts", 20, delegate { if (S.State == SessionState.InWorld) away = Me; return S.State == SessionState.Downloading || S.State == SessionState.LoadingWorld; });
        yield return Until("!new world copy is loaded", 60, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(0.2f);
        Check("guest stays where it was", Vector3.Distance(Me, away) < 4f, Vec(Me) + " vs " + Vec(away));
        yield return Until("day follows the host", 5, delegate { return World.dayManager.Day.ToString() == Value("host_day"); });
        Signal("guest_after_day");
        yield return Until("~", 15, delegate { return Seen("host_counts2"); });
        h = Value("host_counts2").Split('|');
        yield return Until("items match after the night", 6, delegate { return S.Items.Count.ToString() == h[0]; });
        Write("      items " + S.Items.Count + "/" + World.rigidTransformManager.Count + " host " + h[0]);
        Check("pups and parts match after the night", S.Creatures.Count.ToString() == h[1] && PlacedParts().ToString() == h[2], S.Creatures.Count + "/" + PlacedParts() + " vs " + h[1] + "/" + h[2]);

        away = Me;
        S.Leave();
        yield return Pause(1f);
        yield return Until("!guest is back in the menu", 40, delegate { return InMenu; });
        Signal("guest_left");
        yield return Until("~", 30, delegate { return Seen("host_saved"); });
        S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        yield return Until("!guest rejoins", 60, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(0.2f);
        Check("rejoining restores the position", Vector3.Distance(Me, away) < 4f, Vec(Me) + " vs " + Vec(away));
        _ended = null;
        Signal("guest_back");
        yield return Until("host closing is announced", 15, delegate { return _ended == "The host closed the world."; });
        yield return Until("guest returns to the menu", 40, delegate { return InMenu; });
    }
}
