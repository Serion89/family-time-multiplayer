extern alias engine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using family;
using FamilyTimeMP;
using GAT;
using Unity.Mathematics;
using UnityEngine;
using Animator = engine::UnityEngine.Animator;

/// <summary>Plays one side of the automatic test. tests/run.ps1 starts one game as host and one as guest.</summary>
public sealed partial class PilotMod : IMultiplayerMod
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
    private SlowTransport _transport;
    private bool _unreachable;

    private Session S { get { return Plugin.Instance.Session; } }

    public void OnLoad()
    {
        _role = Environment.GetEnvironmentVariable("FTMP_ROLE") ?? "";
        _folder = Environment.GetEnvironmentVariable("FTMP_SYNC") ?? "";
        if (_role == "" || _folder == "") return;
        Plugin.Instance.Config.Port = _role == "ui" ? Port + 1 : Port;
        // Every guest of the scenarios plays over a slow, uneven line. FTMP_LATENCY is "one way,jitter" in milliseconds.
        if (_role == "guest" || _role == "relay-a" || _role == "relay-b")
        {
            string[] line = (Environment.GetEnvironmentVariable("FTMP_LATENCY") ?? "120,80").Split(',');
            MultiplayerApi.UseTransport(delegate { return _transport = new SlowTransport((int)Number(line[0]), (int)Number(line[1]), _unreachable); });
        }
        int router;
        if (_role == "host" && int.TryParse(Environment.GetEnvironmentVariable("FTMP_IGD") ?? "", out router))
        {
            Upnp.TestGateway = new IPEndPoint(IPAddress.Loopback, router);
            Plugin.Instance.Config.Upnp = true;
        }
        Plugin.Instance.Config.Password = "secret";
        Plugin.Instance.Config.WorldName = "Pilot";
        Plugin.Instance.Config.StarterPups = _role == "host" ? 2 : 0;
        Plugin.Instance.Config.PlayerName = _role.EndsWith("host") ? "Hanna" : _role == "relay-b" ? "Bea" : "Gus";
        MultiplayerApi.ChatReceived += delegate (PlayerInfo p, string text) { _chat.Add(p.Name + ":" + text); };
        MultiplayerApi.OnMessage(Id, delegate (int sender, ByteReader r) { _messages.Add(sender + ":" + r.String()); });
        S.Ended += delegate (string reason) { _ended = reason; };
        if (_role == "friend") FriendSetup();
        _script = _role == "friend" ? Friend() : _role == "host" ? Host() : _role == "ui" ? Pictures() : _role == "guest" ? Guest() : _role == "load-host" ? Load(true) : _role == "load-guest" ? Load(false) : _role == "relay-host" ? RelayHost() : _role == "relay-a" ? RelayA() : RelayB();
    }

    public void OnUpdate()
    {
        if (_script == null) return;
        Background.KeepRunning(true); // the window may have no focus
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
    private static int Alive(int template) { return World.gat.GetAllHandlesByTemplate(template).Length; }
    private static int AliveAt(int template, Vector3 position)
    {
        int count = 0;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(template)) if (Vector3.Distance(Where(h), position) < 5f) count++;
        return count;
    }
    // Something that no pup eats.
    private static int CordTemplate() { return Named("cord_"); }
    private static int Named(string start)
    {
        for (int i = 0; i < World.gat.GetTemplateEntries().Count; i++)
        {
            Template t = World.gat.GetTemplateEntries()[i].template;
            if (t != null && t.name.StartsWith(start)) return i;
        }
        return -1;
    }
    // Pups that this game keeps out of the player's calls and orders.
    private static int LockedPups()
    {
        int locked = 0;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex)) if (World.commandOwnershipService.IsCommandLocked(h)) locked++;
        return locked;
    }

    private static Handle OwnPup()
    {
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex)) if (!World.commandOwnershipService.IsCommandLocked(h)) return h;
        return Handle.Null;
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

    // ---- One chicken for everybody ----

    private static int Chicken() { return Named("hen_"); }

    private static string Census()
    {
        string all = "";
        for (int i = 0; i < World.gat.GetTemplateEntries().Count; i++)
        {
            Template t = World.gat.GetTemplateEntries()[i].template;
            if (t != null && Alive(i) > 0) all += t.name + " " + Alive(i) + ", ";
        }
        return all;
    }

    private static Handle NearestOf(int template, Vector3 position)
    {
        Handle best = Handle.Null;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(template))
            if (best.isNull || Vector3.Distance(Where(h), position) < Vector3.Distance(Where(best), position)) best = h;
        return best;
    }

    private IEnumerator HuntHost()
    {
        int chicken = Chicken();
        Check("there is a chicken to hunt", chicken >= 0);
        int had = Alive(chicken);
        Vector3 at = Me + new Vector3(3f, 0.5f, 3f);
        Handle first = World.gat.CreateInstance(Matrix4x4.TRS(at, Quaternion.identity, Vector3.one), chicken, null);
        yield return Pause(1.5f);
        Signal("chicken", chicken + "|" + (had + 1) + "|" + Vec(Where(first)));
        yield return Until("guest sees the chicken", 15, delegate { return Seen("guest_sees_chicken"); });
        Vector3 there = Parse(Value("guest_sees_chicken"));
        Check("both see it at the same place", Flat(Where(first), there) < 2f, Vec(Where(first)) + " vs " + Vec(there));
        int before = S.Creatures.Total;
        World.gatUtilities.KillInstance(first, Where(first));
        yield return Until("the host's kill leaves meat", 5, delegate { return Alive(chicken) == had && S.Creatures.Total > before - 1; });
        yield return Pause(1.5f);
        Signal("host_killed", had + "|" + Census());

        yield return Until("the guest's chicken arrives", 20, delegate { return Seen("guest_hunts") && Alive(chicken) == had + 1; });
        yield return Until("the guest's kill arrives: the chicken is dead here too", 40, delegate { return Seen("guest_killed") && Alive(chicken) == had; });
        int heard = 0;
        yield return Until("the same animals and food after the guest's kill", 10, delegate
        {
            while (Seen("guest_has_" + (heard + 1))) heard++;
            return Seen("guest_has_" + heard) && Census() == Value("guest_has_" + heard);
        });
        Write("      host  " + Census());
        Write("      guest " + Value("guest_has_" + heard));
        Signal("hunt_done");
    }

    private IEnumerator HuntGuest()
    {
        yield return Until("~", 60, delegate { return Seen("chicken"); });
        string[] c = Value("chicken").Split('|');
        int chicken = int.Parse(c[0]);
        yield return Until("the host's chicken is here", 10, delegate { return Alive(chicken).ToString() == c[1]; });
        yield return Pause(1f);
        Signal("guest_sees_chicken", Vec(Where(NearestOf(chicken, Parse(c[2]))))); // others may be closer to us
        yield return Until("the host's kill arrives: the chicken is dead here too", 15, delegate { return Seen("host_killed") && Alive(chicken).ToString() == Value("host_killed").Split('|')[0]; });
        yield return Until("the same animals and food after the host's kill", 10, delegate { return Census() == Value("host_killed").Split('|')[1]; });
        Write("      host  " + Value("host_killed").Split('|')[1]);
        Write("      guest " + Census());

        // Our own pups get the order to attack, as from the player's hand.
        int had = Alive(chicken);
        Handle pup = OwnPup();
        Check("the guest has a pup to send", !pup.isNull);
        World.gat.SetInstanceMatrix(pup, Matrix4x4.TRS(Me + new Vector3(2f, 0.5f, 0f), Quaternion.identity, Vector3.one), true, true, true);
        Handle prey = World.gat.CreateInstance(Matrix4x4.TRS(Me + new Vector3(4f, 0.5f, 0f), Quaternion.identity, Vector3.one), chicken, null);
        Signal("guest_hunts");
        yield return Pause(3f);
        AttackCommandController orders = (AttackCommandController)typeof(CommandService).GetField("_attack", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(World.commandService);
        orders.BeginContinuousSelection(prey, Where(prey));
        orders.StopContinuousSelection();
        yield return Pause(0.5f);
        List<Handle> attackers = new List<Handle>(), attacked = new List<Handle>();
        GameAccess.GetAttack(attackers, attacked);
        Check("own pups attack the chicken", attackers.Count > 0 && attacked.Contains(prey), attackers.Count + " pups, " + attacked.Count + " targets");
        yield return Until("own pups kill the chicken", 30, delegate { return Alive(chicken) == had; });
        yield return Pause(3f);
        Check("the killed chicken does not come back", Alive(chicken) == had, Alive(chicken) + " vs " + had);
        // A fish that only died here comes back after some seconds, so the numbers are sent again and again.
        Signal("guest_killed");
        float next = 0f;
        int sent = 0;
        yield return Until("~", 30, delegate
        {
            if (Time.realtimeSinceStartup > next) { next = Time.realtimeSinceStartup + 0.5f; Signal("guest_has_" + sent++, Census()); }
            return Seen("hunt_done");
        });
    }

    // ---- Wolf Mama, soup and the night ----

    private static WolfMama Mama { get { return WolfMama.ActiveInstance; } }

    private IEnumerator FamilyHost()
    {
        yield return Until("the guest's Wolf Mama is visible", 15, delegate { return S.People.Mamas.Find(GuestId) != null; });
        Check("every game has one real Wolf Mama", engine::UnityEngine.Object.FindObjectsByType<WolfMama>(FindObjectsSortMode.None).Length == 1);
        yield return Until("~", 20, delegate { return Seen("mama_moved"); });
        Vector3 there = Parse(Value("mama_moved"));
        yield return Until("the guest's Wolf Mama walks along", 10, delegate { return Flat(S.People.Mamas.Find(GuestId).position, there) < 1.5f; });
        Animator puppet = S.People.Mamas.Find(GuestId).GetComponentInChildren<Animator>();
        Signal("mama_seen");
        yield return Until("the guest's Wolf Mama cheers here too", 10, delegate { return puppet.GetCurrentAnimatorStateInfo(0).IsName("standing_cheer1"); });
        Signal("mama_cheered");

        // One portion left, and two players who take it in the same moment.
        Vector3Int pot = ReadCell(Value("stations"));
        S.TeleportLocalPlayer((Vector3)pot + new Vector3(0f, 0.5f, -2f));
        byte recipe = 0;
        for (byte r = 1; r < 8 && recipe == 0; r++) if (GameAccess.PotNeeds(r) != null && GameAccess.PotNeeds(r).Length > 0 && GameAccess.PotMaxServings(r) > 0) recipe = r;
        Pot old;
        PotAt(pot, out old);
        Pot last = new Pot { Recipe = recipe, Water = true, Wood = true, Servings = 1, Counts = GameAccess.PotNeeds(recipe) };
        Check("a cauldron with one portion", recipe != 0 && GameAccess.SetPot(pot, BuildPart.Rotation.R_0, S.Stations.PartAt(StationSync.Cauldron, pot, BuildPart.Rotation.R_0), last, old));
        Handle bowl = World.gat.CreateInstance(Matrix4x4.TRS(Me + new Vector3(1f, 0.5f, 0f), Quaternion.identity, Vector3.one), Bowl(), null);
        yield return Pause(1.5f);
        Check("host picks up a bowl", (bool)Hand("GrabHandleImmediately", bowl));
        yield return Until("~", 20, delegate { return Seen("soup_ready"); });
        Signal("soup_go");
        Check("host takes the last portion", TakeSoup(pot, bowl));
        yield return Pause(5f);
        Check("host has the soup", World.commandService.BowlHasSoup(bowl));
        int full = 0;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(Bowl())) if (World.commandService.BowlHasSoup(h)) full++;
        Check("one portion fills one bowl", full == 1, full + " full bowls");
        Signal("soup_full", full.ToString());
        yield return Until("~", 20, delegate { return Seen("soup_done"); });
        PlayerController.hand.ReleaseCarriedGAT();
    }

    private IEnumerator FamilyGuest()
    {
        yield return Until("the host's Wolf Mama is visible", 15, delegate { return S.People.Mamas.Find(1) != null; });
        Check("every game has one real Wolf Mama", engine::UnityEngine.Object.FindObjectsByType<WolfMama>(FindObjectsSortMode.None).Length == 1);
        Check("the two Wolf Mamas do not stand in each other", Flat(Mama.transform.position, S.People.Mamas.Find(1).position) > 0.5f,
            Vec(Mama.transform.position) + " and " + Vec(S.People.Mamas.Find(1).position));
        Check("guest moves its Wolf Mama", GameAccess.PlaceMama(Mama, Me + new Vector3(2f, 0.2f, -2f), Vector3.forward));
        yield return Pause(1f);
        Signal("mama_moved", Vec(Mama.transform.position));
        yield return Until("~", 20, delegate { return Seen("mama_seen"); });
        Mama.PlayAnimation("standing_cheer1", BodyState.STANDING);
        yield return Until("~", 20, delegate { return Seen("mama_cheered"); });

        Vector3Int pot = ReadCell(Value("stations"));
        S.TeleportLocalPlayer((Vector3)pot + new Vector3(0f, 0.5f, 12f)); // as far as a pup may go for it
        Handle bowl = World.gat.CreateInstance(Matrix4x4.TRS(Me + new Vector3(1f, 0.5f, 0f), Quaternion.identity, Vector3.one), Bowl(), null);
        yield return Pause(1.5f);
        Check("guest picks up a bowl", (bool)Hand("GrabHandleImmediately", bowl));
        Pot state;
        yield return Until("the last portion is there", 15, delegate { return PotAt(pot, out state) && state.Servings == 1; });
        yield return Pause(1f);
        Signal("soup_ready");
        yield return Until("~", 20, delegate { return Seen("soup_go"); });
        Check("guest takes the last portion too", TakeSoup(pot, bowl), Vector3.Distance(Me, pot).ToString("0.0") + " m away");
        yield return Until("the host takes it back: the guest's bowl is empty", 10, delegate { return !World.commandService.BowlHasSoup(bowl); });
        yield return Until("~", 20, delegate { return Seen("soup_full"); });
        int full = 0;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(Bowl())) if (World.commandService.BowlHasSoup(h)) full++;
        Check("the same bowls are full here", full.ToString() == Value("soup_full"), full + " vs " + Value("soup_full"));
        Check("the cauldron is empty here too", !PotAt(pot, out state) || state.Servings == 0);
        PlayerController.hand.ReleaseCarriedGAT();
        Signal("soup_done");
    }

    private static int Bowl()
    {
        for (int i = 0; i < World.gat.GetTemplateEntries().Count; i++)
        {
            Template t = World.gat.GetTemplateEntries()[i].template;
            if (t != null && t.name.ToLowerInvariant().Contains("bowl")) return i;
        }
        return -1;
    }

    private static bool TakeSoup(Vector3Int pot, Handle bowl)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        object[] place = { pot, BuildPart.Rotation.R_0, null };
        if (!(bool)typeof(BuildPartManager).GetMethod("TryGetLogicData", any, null, new[] { typeof(Vector3Int), typeof(BuildPart.Rotation), typeof(LogicData).MakeByRefType() }, null)
            .Invoke(World.buildPartManager, place)) return false;
        return (bool)typeof(CauldronLogicManager).GetMethod("TryFillBowl", any, null, new[] { typeof(LogicData), typeof(Handle), typeof(bool) }, null)
            .Invoke(World.cauldronLogicManager, new object[] { place[2], bowl, true });
    }

    // Asks a bed like a click on it, and says yes to everything it asks.
    private object GoToBed(string name)
    {
        engine::UnityEngine.Object.FindFirstObjectByType<BedManager>().OnPrimary(default(LogicData));
        float next = Time.realtimeSinceStartup + 0.3f;
        return Until(name, 15, delegate
        {
            if (S.People.Night.InBed) return true;
            if (Time.realtimeSinceStartup < next || !World.promptUI.IsShowing) return false;
            next = Time.realtimeSinceStartup + 0.3f;
            World.promptUI.Consent(true);
            return false;
        });
    }

    // ---- Everybody acts at the same moment ----

    private static BuildPart Template(int index) { return World.buildPartManager.BuildPartTemplates[index]; }
    private static bool Placed(int template, Vector3Int cell) { return World.buildPartManager.IsBuildPartPlaced(Template(template), cell, BuildPart.Rotation.R_0); }
    // Another part that has no room next to the first one, by the game's own rule.
    private static int OtherPart(int first, Vector3Int cell)
    {
        System.Reflection.MethodInfo overlaps = typeof(BuildSync).GetMethod("Overlaps", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        IReadOnlyList<BuildPart> t = World.buildPartManager.BuildPartTemplates;
        for (int i = 0; i < t.Count; i++)
            if (i != first && t[i] != null && t[i].rigidTransformPrefab == null && t[i].spawnTemplate == null && !t[i].alignToTerrain
                && (bool)overlaps.Invoke(null, new object[] { t[i], cell, BuildPart.Rotation.R_0 })) return i;
        return first;
    }
    private static RigidTransform Nearest(Vector3 position)
    {
        RigidTransform nearest = null;
        for (int i = 0; i < World.rigidTransformManager.Count; i++)
        {
            RigidTransform b;
            if (World.rigidTransformManager.TryGetManagedRigid(i, out b) && (nearest == null || Vector3.Distance(b.position, position) < Vector3.Distance(nearest.position, position))) nearest = b;
        }
        return nearest;
    }

    // What one player does in one frame when taking something: the refund appears, then the thing is gone.
    private static void Take(string kind, int template, Vector3Int cell, Vector3 victim)
    {
        RigidTransform target = kind == "item" ? Nearest(victim) : null;
        Spawn(1, new Vector3(0f, 2f, 1f));
        if (kind == "item") World.rigidTransformManager.Delete(target);
        else if (kind == "plan") World.buildPlanManager.RemoveBuildPlan(GameAccess.FindPlan(template, cell, BuildPart.Rotation.R_0));
        else World.buildPartManager.RemoveBuildPart(template, cell, BuildPart.Rotation.R_0);
    }

    private static bool There(string kind, int template, Vector3Int cell)
    {
        return kind == "plan" ? GameAccess.FindPlan(template, cell, BuildPart.Rotation.R_0) != null : Placed(template, cell);
    }

    private IEnumerator ContestHost(string name, params string[] guests)
    {
        int slot = 0;
        foreach (string kind in new[] { "part", "plan", "item", "build" })
        {
            string round = name + "_" + kind;
            int template = FindPart(false), other = template;
            Vector3Int cell = CellAt(3 + 2 * slot++, 6, -9);
            if (kind == "build")
            {
                World.buildPartManager.CreateBuildPart(template, cell, BuildPart.Rotation.R_0);
                other = OtherPart(template, cell);
                World.buildPartManager.RemoveBuildPart(template, cell, BuildPart.Rotation.R_0);
                Check("two parts for one place", other != template, Template(template).name + ", " + Template(other).name);
            }
            Vector3 victim = Me + new Vector3(-4f, 1f, 2f);
            if (kind == "part") World.buildPartManager.CreateBuildPart(template, cell, BuildPart.Rotation.R_0);
            if (kind == "plan") World.buildPlanManager.CreateBuildPlan(template, cell, BuildPart.Rotation.R_0, 1f);
            if (kind == "item") Spawn(0, new Vector3(-4f, 1f, 2f));
            yield return Pause(2f);
            if (kind == "item") victim = Nearest(victim).position;
            Signal(round, template + "|" + other + "|" + cell.x + "|" + cell.y + "|" + cell.z + "|" + Vec(victim) + "|" + S.Items.Count);
            yield return Until("~", 30, delegate { foreach (string g in guests) if (!Seen(round + "_" + g)) return false; return true; });
            int before = S.Items.Count;
            Signal(round + "_go");
            if (kind == "build") World.buildPartManager.CreateBuildPart(template, cell, BuildPart.Rotation.R_0);
            else Take(kind, template, cell, victim);
            yield return Pause(3f);
            if (kind == "build") Check("conflicting build: the host's part stays", Placed(template, cell) && !Placed(other, cell));
            else
            {
                Check("same " + kind + " taken by everybody: one refund", S.Items.Count == before + (kind == "item" ? 0 : 1), before + " then " + S.Items.Count);
                if (kind != "item") Check("the " + kind + " is gone", !There(kind, template, cell));
            }
            Signal(round + "_end", S.Items.Count.ToString());
            yield return Pause(1f);
        }
    }

    private IEnumerator ContestGuest(string name)
    {
        foreach (string kind in new[] { "part", "plan", "item", "build" })
        {
            string round = name + "_" + kind;
            yield return Until("~", 40, delegate { return Seen(round); });
            string[] v = Value(round).Split('|');
            int template = int.Parse(v[0]), other = int.Parse(v[1]);
            Vector3Int cell = new Vector3Int(int.Parse(v[2]), int.Parse(v[3]), int.Parse(v[4]));
            Vector3 victim = Parse(v[5]);
            yield return Until("the " + kind + " to contest is there", 10, delegate
            {
                return S.Items.Count.ToString() == v[6] && (kind == "item" || kind == "build" || There(kind, template, cell));
            });
            Signal(round + "_" + _role);
            yield return Until("~", 30, delegate { return Seen(round + "_go"); });
            if (kind == "build") World.buildPartManager.CreateBuildPart(other, cell, BuildPart.Rotation.R_0);
            else Take(kind, template, cell, victim);
            yield return Until("~", 20, delegate { return Seen(round + "_end"); });
            yield return Pause(1f);
            if (kind == "build") Check("conflicting build: the host's part is here, not mine", Placed(template, cell) && !Placed(other, cell));
            else
            {
                Check("after the " + kind + " contest the items match", S.Items.Count.ToString() == Value(round + "_end"), S.Items.Count + " vs " + Value(round + "_end"));
                if (kind != "item") Check("the " + kind + " stays gone", !There(kind, template, cell));
            }
        }
    }

    // ---- Movement over a bad line, markers, emotes, a lost connection ----

    // ---- Stations, doors, hand to hand ----

    private static int Index(BuildPart part) { return World.buildPartManager.GetTemplateIndex(part); }

    private static Vector3Int ReadCell(string s) { Vector3 v = Parse(s); return new Vector3Int((int)v.x, (int)v.y, (int)v.z); }

    private static bool PotAt(Vector3Int cell, out Pot pot)
    {
        object key = (cell, BuildPart.Rotation.R_0);
        bool there = GameAccess.Pots.Contains(key);
        pot = there ? GameAccess.ReadPot(GameAccess.Pots[key]) : default(Pot);
        return there;
    }

    private static void Fill(Vector3Int cell, bool water, bool wood)
    {
        BuildPart current = Plugin.Instance.Session.Stations.PartAt(StationSync.Cauldron, cell, BuildPart.Rotation.R_0);
        Pot old;
        PotAt(cell, out old);
        Pot pot = new Pot { Recipe = old.Recipe, Water = water, Wood = wood, Counts = old.Counts };
        GameAccess.SetPot(cell, BuildPart.Rotation.R_0, current, pot, old);
    }

    private IEnumerator PlayHost()
    {
        Vector3Int pot = CellAt(4, 0, 4), door = CellAt(-4, 0, 4);
        int empty = Index(GameAccess.PotParts()[0]);
        Check("host places a cauldron", World.buildPartManager.CreateBuildPart(empty, pot, BuildPart.Rotation.R_0));
        List<DoorBuildPartPair> doors = GameAccess.Doors();
        int closed = doors.Count == 0 ? -1 : Index(doors[0].closedState);
        if (closed >= 0) Check("host places a door", World.buildPartManager.CreateBuildPart(closed, door, BuildPart.Rotation.R_0));
        Signal("stations", Vec(pot) + "," + closed);
        Signal("door", Vec(door));
        yield return Until("~", 20, delegate { return Seen("stations_seen"); });
        Fill(pot, true, false);
        Pot state;
        yield return Until("guest's firewood arrives and the water stays", 15, delegate { return PotAt(pot, out state) && state.Water && state.Wood; });
        if (closed >= 0)
        {
            Check("host opens the door", World.buildPartManager.TryReplaceBuildPart(doors[0].closedState, door, BuildPart.Rotation.R_0, doors[0].openState));
            yield return Until("~", 15, delegate { return Seen("door_open"); });
        }
        RigidTransform log = Spawn(0, new Vector3(0f, 1f, 1f));
        yield return Pause(1f);
        if (GameAccess.TryHold(PlayerController.hand, log))
        {
            Check("host hands an item over", S.Items.Give(1, GuestId, S.Items.IdInHand()));
            yield return Until("the item left the host's hand", 5, delegate { return !PlayerController.hand.IsHandCarrying; });
            yield return Until("~", 15, delegate { return Seen("received"); });
        }
        Signal("played");
    }

    private IEnumerator PlayGuest()
    {
        yield return Until("~", 40, delegate { return Seen("door"); });
        string[] told = Value("stations").Split(',');
        Vector3Int pot = ReadCell(Value("stations")), door = ReadCell(Value("door"));
        int closed = int.Parse(told[3]);
        yield return Until("guest sees the cauldron", 15, delegate { return S.Stations.PartAt(StationSync.Cauldron, pot, BuildPart.Rotation.R_0) != null; });
        Signal("stations_seen");
        Pot state;
        yield return Until("host's water arrives", 15, delegate { return PotAt(pot, out state) && state.Water; });
        Fill(pot, true, true);
        if (closed >= 0)
        {
            DoorBuildPartPair pair = GameAccess.Doors()[0];
            yield return Until("host's door opens here, once", 15, delegate
            {
                return World.buildPartManager.IsBuildPartPlaced(pair.openState, door, BuildPart.Rotation.R_0)
                    && !World.buildPartManager.IsBuildPartPlaced(pair.closedState, door, BuildPart.Rotation.R_0);
            });
            Signal("door_open");
        }
        yield return Until("~", 30, delegate { return Seen("played") || PlayerController.hand.IsHandCarrying; });
        if (PlayerController.hand.IsHandCarrying)
        {
            Check("guest holds what was handed over", S.Items.IdInHand() != 0);
            Signal("received");
            PlayerController.hand.ReleaseCarriedRigid(PlayerController.hand.HandCarriedRigid);
        }
        yield return Until("~", 15, delegate { return Seen("played"); });
    }

    private IEnumerator TogetherHost()
    {
        IEnumerator contest = ContestHost("two", "guest");
        while (contest.MoveNext()) yield return null;

        // Walk at a steady 4 m/s while the guest watches.
        yield return Until("~", 20, delegate { return Seen("watching"); });
        Vector3 forward = Quaternion.Euler(0f, GameAccess.Yaw(World.playerController), 0f) * Vector3.forward, start = Me;
        float began = Time.unscaledTime;
        Signal("walk");
        yield return Until("~", 20, delegate
        {
            Vector3 at = start + forward * (4f * (Time.unscaledTime - began));
            at.y = World.heightfield.GetWorldHeight(at.x, at.z);
            World.playerController.TeleportTo(at, forward);
            return Time.unscaledTime - began > 4f;
        });
        yield return Until("~", 20, delegate { return Seen("watched"); });

        S.People.PlaceMarker(Me + Vector3.up * 2f);
        yield return Until("guest marker arrives, the fourth one in a row does not", 15, delegate
        {
            if (!Seen("marked")) return false;
            foreach (Marker m in S.People.Markers) if (m.Owner == GuestId) return Mathf.Abs(m.Position.y - Number(Value("marked")) - 3f) < 0.1f;
            return false;
        });
        Check("host can wave", S.People.StartEmote(PlayerSync.Wave));
        yield return Until("~", 15, delegate { return Seen("saw_wave"); });
        S.TeleportLocalPlayer(Me + new Vector3(1.5f, 0f, 0f));
        yield return Until("walking ends the emote", 5, delegate { return S.People.Emote == 0; });
        Signal("moved");

        int old = GuestId;
        yield return Until("guest is back after a cut connection", 60, delegate { return Seen("back_once") && S.Players.Count == 2 && GuestId != old; });
        old = GuestId;
        yield return Until("a dead connection is replaced", 60, delegate { return Seen("back_twice") && S.Players.Count == 2 && GuestId != old; });
    }

    private IEnumerator TogetherGuest()
    {
        IEnumerator contest = ContestGuest("two");
        while (contest.MoveNext()) yield return null;

        Signal("watching");
        yield return Until("~", 30, delegate { return Seen("walk"); });
        yield return Pause(1.5f);
        RemotePlayer host = S.People.Find(1);
        Vector3 last = host.Position;
        float until = Time.unscaledTime + 2f;
        int frames = 0, uneven = 0;
        yield return Until("~", 20, delegate
        {
            float speed = Flat(host.Position, last) / Mathf.Max(Time.unscaledDeltaTime, 0.001f);
            last = host.Position;
            frames++;
            if (speed < 2f || speed > 6f) uneven++;
            return Time.unscaledTime > until;
        });
        Check("the walking host moves evenly despite jitter", uneven * 10 < frames, uneven + " of " + frames + " frames off");
        Signal("watched");

        yield return Until("host marker arrives", 15, delegate { foreach (Marker m in S.People.Markers) if (m.Owner == 1) return true; return false; });
        float height = Me.y;
        for (int i = 1; i <= 10; i++) S.People.PlaceMarker(Me + Vector3.up * i);
        Signal("marked", height.ToString(System.Globalization.CultureInfo.InvariantCulture));
        yield return Until("host is seen waving", 15, delegate { return host.Emote == PlayerSync.Wave; });
        Signal("saw_wave");
        yield return Until("~", 15, delegate { return Seen("moved"); });
        yield return Until("the wave ends", 10, delegate { return host.Emote == 0; });

        S.TeleportLocalPlayer(Me + new Vector3(0f, 0f, -18f));
        yield return Pause(2f);
        foreach (string way in new[] { "once", "twice" })
        {
            Vector3 away = Me;
            _ended = null;
            if (way == "once") Cut();
            else _transport.Forget(); // the host does not notice
            yield return Until("connection lost " + way, 10, delegate { return S.State != SessionState.InWorld; });
            yield return Until("!guest gets back " + way, 90, delegate { return S.State == SessionState.InWorld && S.Retry == 0; });
            yield return Pause(1f);
            Check("back at the old place " + way, Vector3.Distance(Me, away) < 4f, Vec(Me) + " vs " + Vec(away));
            Check("the session did not end " + way, _ended == null, _ended);
            Signal("back_" + way);
            yield return Pause(2f);
        }
    }

    private void Cut() { _transport.Cut(); }

    // A connection with delay and jitter, which can also be broken on purpose. Only the tests have it.
    private sealed class SlowTransport : ITransport
    {
        private struct Held { public float Due; public byte[] Packet; public bool Droppable; public TransportEvent Event; }

        private readonly TcpTransport _inner = new TcpTransport();
        private readonly Queue<Held> _out = new Queue<Held>(), _in = new Queue<Held>();
        private readonly System.Random _random = new System.Random(17);
        private readonly int _latency, _jitter;
        private readonly bool _unreachable;
        private float _lastOut, _lastIn;
        private bool _forgotten, _abandoned;

        public SlowTransport(int latency, int jitter, bool unreachable) { _latency = latency; _jitter = jitter; _unreachable = unreachable; }

        // Like TCP: late, but never out of order.
        private float Due(ref float last)
        {
            return last = Mathf.Max(last, Time.unscaledTime + (_latency + _random.Next(0, _jitter + 1)) / 1000f);
        }

        public bool StartServer(int port, int maxPeers, out string error) { return _inner.StartServer(port, maxPeers, out error); }
        public void StartClient(string address, int port) { _inner.StartClient(address, _unreachable ? 1 : port); }
        public void Stop() { if (_abandoned) return; Flush(true); _inner.Stop(); }
        public void Disconnect(int peerId, byte[] lastPacket) { Flush(true); _inner.Disconnect(peerId, lastPacket); }
        public int GetPing(int peerId) { return _inner.GetPing(peerId); }
        public int QueuedBytes(int peerId) { return _inner.QueuedBytes(peerId); }

        public bool Send(int peerId, byte[] packet, bool droppable)
        {
            _out.Enqueue(new Held { Due = Due(ref _lastOut), Packet = packet, Droppable = droppable });
            return true;
        }

        private void Flush(bool all)
        {
            while (_out.Count > 0 && (all || _out.Peek().Due <= Time.unscaledTime))
            {
                Held held = _out.Dequeue();
                _inner.Send(Protocol.HostId, held.Packet, held.Droppable);
            }
        }

        public bool Poll(out TransportEvent transportEvent)
        {
            transportEvent = new TransportEvent();
            if (_forgotten)
            {
                _forgotten = false;
                transportEvent = new TransportEvent { Type = TransportEventType.Disconnected, PeerId = Protocol.HostId, Reason = "Test cut." };
                _keep.Add(_inner); // stays open, so the host notices nothing
                return true;
            }
            Flush(false);
            TransportEvent next;
            while (_inner.Poll(out next)) _in.Enqueue(new Held { Due = Due(ref _lastIn), Event = next });
            if (_in.Count == 0 || _in.Peek().Due > Time.unscaledTime) return false;
            transportEvent = _in.Dequeue().Event;
            return true;
        }

        private static readonly List<TcpTransport> _keep = new List<TcpTransport>();

        /// <summary>Drops the connection on this side only.</summary>
        public void Forget() { _forgotten = _abandoned = true; }

        /// <summary>Closes the socket under the connection, like a network that goes away.</summary>
        public void Cut()
        {
            System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            object run = typeof(TcpTransport).GetField("_run", any).GetValue(_inner);
            // A copy: the network threads take a closed connection out of the list.
            foreach (object peer in new ArrayList(((IDictionary)run.GetType().GetField("Peers", any).GetValue(run)).Values))
                ((Socket)peer.GetType().GetField("Socket", any).GetValue(peer)).Close();
        }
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
        IEnumerator contest = ContestHost("three", "relay-a", "relay-b");
        while (contest.MoveNext()) yield return null;
        yield return Until("~", 40, delegate { return Seen("b_checked"); });
        string[] b = Value("b_plan").Split('|');
        Vector3Int place = new Vector3Int(int.Parse(b[1]), int.Parse(b[2]), int.Parse(b[3]));
        yield return Until("a guest's blueprint is the same here", 5, delegate { return There("plan", int.Parse(b[0]), place).ToString() == b[4] && There("part", int.Parse(b[0]), place).ToString() == b[5]; });
        Write("      plan " + b[4] + ", part " + b[5]);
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
        if (_role == "relay-a") Signal("a_key", Plugin.Instance.Config.PlayerKey);
        else
        {
            // A copied settings file: the same player key in a second game.
            string own = Plugin.Instance.Config.PlayerKey;
            yield return Until("~", 60, delegate { return Seen("a_in"); });
            Plugin.Instance.Config.PlayerKey = Value("a_key");
            S.Join("127.0.0.1:" + Port, 0, "secret", out error);
            yield return Until("a second game with the same key is turned away", 30, delegate { return _ended == "You are already in this world."; });
            Plugin.Instance.Config.PlayerKey = own;
            _ended = null;
            yield return Pause(1f);
        }
        S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        yield return Until("!in the world", 60, delegate { return S.State == SessionState.InWorld; });
        Signal(_role == "relay-a" ? "a_in" : "b_in");
        yield return Until("sees both others", 45, delegate { int n = 0; foreach (RemotePlayer r in S.People.Remotes) if (r.Visible) n++; return n == 2; });
        yield return Until("~", 30, delegate { return Seen("a_in") && Seen("b_in"); });
        IEnumerator contest = ContestGuest("three");
        while (contest.MoveNext()) yield return null;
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
        // Whatever other mods in this copy of the game do with it, the host has to see the same thing.
        int own = FindPart(false);
        Vector3Int place = CellAt(11, 6, -9);
        World.buildPlanManager.CreateBuildPlan(own, place, BuildPart.Rotation.R_0, 1f);
        yield return Pause(1f);
        Signal("b_plan", own + "|" + place.x + "|" + place.y + "|" + place.z + "|" + There("plan", own, place) + "|" + There("part", own, place));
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

        Vector3 look = Quaternion.Euler(0f, GameAccess.Yaw(World.playerController) + 90f, 0f) * Vector3.forward;
        World.playerController.TeleportTo(Me, look);
        yield return Pause(0.5f);
        foreach (string side in new[] { "mama_front", "mama_side", "mama_back" })
        {
            Quaternion turn = Quaternion.LookRotation(look) * Quaternion.Euler(0f, side == "mama_front" ? 180f : side == "mama_side" ? 90f : 0f, 0f);
            for (int i = 0; i < 24; i++)
            {
                Vector3 at = Me + look * 2.2f;
                at.y = World.heightfield.GetWorldHeight(at.x, at.z);
                S.People.Mamas.Handle(9, new ByteReader(new ByteWriter().Vector3(at).CompactRotation(turn).Byte(100).Byte(0).Int(0).Byte(0).Int(RemotePlayer.Now).ToArray()));
                if (i == 18) Signal("shot_" + side);
                yield return Pause(0.1f);
            }
        }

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
                S.People.Handle(PacketType.PlayerState, 9, new ByteReader(new ByteWriter().Vector3(at).Float(baseYaw + turns[pose]).Float(0f).Byte((byte)flags).Byte((byte)(pose % 5)).Int(RemotePlayer.Now).ToArray()));
                if (i == 14) Signal("shot_" + poses[pose]);
                if (i == 4 && pose == 5) { Plugin.Instance.Hud.AddChat(friend, "Found berries over here!"); Plugin.Instance.Hud.OpenChat(); }
                yield return Pause(0.05f);
            }
        }
    }

    private static int PupsNamed(string name)
    {
        int count = 0;
        string found;
        foreach (Handle h in World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex))
            if (World.gatNames.TryGetName(h, out found) && found == name) count++;
        return count;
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
        if (Upnp.TestGateway != null) yield return Until("the router is asked to open the port", 20, delegate { return S.RouterStatus.Contains("is open"); });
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
        yield return Until("the guest's Wolf Mama comes with the guest", 4, delegate
        {
            Transform hers = S.People.Mamas.Find(GuestId);
            return hers != null && Flat(hers.position, S.Players[GuestId].Position) < 4f;
        });
        Write("      she is at " + (S.People.Mamas.Find(GuestId) == null ? "-" : Vec(S.People.Mamas.Find(GuestId).position)) + ", guest at " + Vec(S.Players[GuestId].Position) + ", host's at " + Vec(Mama.transform.position));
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
        yield return Until("the guest's three pups belong to the guest", 5, delegate { return S.Creatures.PupsOf(GuestId) == 3; });
        yield return Until("the host cannot call them", 5, delegate { return LockedPups() == 3; });
        Check("the host's own pups are not locked", !OwnPup().isNull);
        Signal("host_saw_owners");
        Handle[] pups = World.gat.GetAllHandlesByTemplate(World.commandOwnershipService.WorkerTemplateIndex);
        World.gat.DeleteInstance(pups[pups.Length - 1]);
        yield return Pause(1f);
        Signal("host_pup_gone", S.Creatures.Count.ToString());
        // Creatures other than pups, and blueprints
        int food = CordTemplate();
        yield return Until("guest cord arrives", 15, delegate { return Seen("guest_food") && Alive(food) == int.Parse(Value("guest_food")) + 1; });
        Handle[] cords = World.gat.GetAllHandlesByTemplate(food);
        if (cords.Length > 0) World.gat.DeleteInstance(cords[cords.Length - 1]);
        Signal("host_food_gone");
        yield return Until("guest's blueprint is unlocked", 10, delegate { return (GameAccess.UnlockedMaterials & (1 << (int)ConstructionMaterial.IVORY)) != 0; });
        // Handles are equal on both sides for pups from the snapshot.
        Handle pup = FirstPup();
        int uncles = S.Creatures.UnclesSaid;
        World.gat.SetInstanceMatrix(pup, Matrix4x4.TRS(Me + new Vector3(12f, 1f, 0f), Quaternion.identity, Vector3.one), true, true, true);
        yield return Pause(2f);
        Signal("host_pup_moved", pup.stableIndex + "|" + Vec(Where(pup)));
        yield return Until("~", 20, delegate { return Seen("guest_carries_pup"); });
        yield return Pause(1.5f);
        Vector3 guestAt = S.Players[GuestId].Position;
        Check("pup carried by the guest follows on the host", Flat(Where(pup), guestAt) < 3f && Flat(guestAt, Me) > 10f, Vec(Where(pup)) + " guest " + Vec(guestAt));
        Check("the host's pup calls the guest uncle, also here", S.Creatures.UnclesSaid == uncles + (CreatureSync.SaysUncle ? 1 : 0), (S.Creatures.UnclesSaid - uncles) + " times");
        Check("pups can be heard saying it", S.Creatures.CanSpeak == CreatureSync.SaysUncle);
        yield return Until("the guest's name for an own pup arrives", 5, delegate { return PupsNamed("Momo") == 1; });
        Check("a guest cannot name the host's pup", PupsNamed("Stolen") == 0);
        Signal("host_saw_pup");
        yield return Until("the pup is the host's again after it was put down", 10, delegate { return !World.commandOwnershipService.IsCommandLocked(pup) && S.Creatures.PupsOf(1) > 0; });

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
        yield return Until("survives garbage connections", 60, delegate { return Seen("fuzz_done"); });
        Check("guest is still connected", S.Players.Count == 2, S.Players.Count + " players");
        Check("every broken packet got its sender dropped", Value("fuzz_done") == "26 of 26", Value("fuzz_done"));
        IEnumerator together = TogetherHost();
        while (together.MoveNext()) yield return null;
        IEnumerator play = PlayHost();
        while (play.MoveNext()) yield return null;

        IEnumerator hunt = HuntHost();
        while (hunt.MoveNext()) yield return null;
        IEnumerator family = FamilyHost();
        while (family.MoveNext()) yield return null;

        // New day
        yield return Until("~", 10, delegate { return Seen("guest_before_day"); });
        int today = World.dayManager.Day;
        yield return GoToBed("host is in bed");
        yield return Pause(3f);
        Check("the night waits for the guest", GameAccess.IsPlaying && World.dayManager.Day == today);
        Signal("host_bed");
        yield return Until("the night starts when both are in bed", 25, delegate { return GameSession.Instance.IsSleeping; });
        yield return Until("a new day comes", 60, delegate { return World.dayManager.Day != today; });
        Signal("host_day", World.dayManager.Day.ToString());
        yield return Until("the host wakes up", 90, delegate { return GameAccess.IsPlaying; });
        yield return Until("guest got the new day", 90, delegate { return Seen("guest_after_day"); });
        Signal("host_counts2", S.Items.Count + "|" + S.Creatures.Count + "|" + PlacedParts());

        // Leave, rejoin, save, close
        yield return Until("guest left", 30, delegate { return Seen("guest_left") && S.Players.Count == 1; });
        bool saved = false;
        S.SaveWorld(delegate (bool ok) { saved = ok; });
        yield return Until("world is saved", 20, delegate { return saved; });
        Signal("host_saved");
        yield return Until("guest is back", 180, delegate { return Seen("guest_back"); });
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
        yield return Until("the guest has three pups of their own", 5, delegate { return S.Creatures.PupsOf(S.LocalId) == 3; });
        yield return Until("the guest cannot call the host's pups", 5, delegate { return LockedPups() == S.Creatures.PupsOf(1); });
        yield return Until("the bed only asks about own pups", 5, delegate { return World.stateDisplayUI.GetAgentsNotSleepingCount() == S.Creatures.AwakePups && S.Creatures.AwakePups <= 3; });
        int food = CordTemplate(), had = Alive(food), total = S.Creatures.Total;
        Vector3 spot = Me + new Vector3(1f, 0.5f, 1f);
        int here = AliveAt(food, spot); // cords elsewhere come and go with the chunks
        World.gat.CreateInstance(Matrix4x4.TRS(spot, Quaternion.identity, Vector3.one), food, null);
        yield return Until("own cord is registered", 12, delegate { return S.Creatures.Total >= total + 1; });
        yield return Pause(1.5f);
        Check("own cord is not doubled", AliveAt(food, spot) <= here + 1, AliveAt(food, spot) + " vs " + (here + 1));
        yield return Until("no cord is missing", 10, delegate { return AliveAt(food, spot) == here + 1; });
        World.buildPartManager.UnlockConstructionMaterial(ConstructionMaterial.IVORY);
        Signal("guest_food", had.ToString());
        Signal("guest_pup", (pups + 1).ToString());
        yield return Until("~", 20, delegate { return Seen("host_saw_owners"); });
        yield return Until("~", 20, delegate { return Seen("host_pup_gone"); });
        yield return Until("removed pup disappears", 10, delegate { return S.Creatures.Count.ToString() == Value("host_pup_gone"); });
        yield return Until("~", 20, delegate { return Seen("host_food_gone"); });
        yield return Until("the host's removal of a cord arrives", 10, delegate { return Alive(food) == had; });
        yield return Until("~", 20, delegate { return Seen("host_pup_moved"); });
        string[] pm = Value("host_pup_moved").Split('|');
        Handle pup = new Handle { stableIndex = (ushort)int.Parse(pm[0]) };
        yield return Until("moved pup follows the host", 8, delegate { return Flat(Where(pup), Parse(pm[1])) < 1.5f; });
        Write("      pup at " + Vec(Where(pup)) + ", host " + pm[1] + ", average " + S.Creatures.AverageError().ToString("0.00") + " m");
        int uncles = S.Creatures.UnclesSaid;
        Check("guest picks up a pup", (bool)Hand("GrabHandleImmediately", pup));
        yield return Until("the host's pup says uncle", 3, delegate { return S.Creatures.UnclesSaid == uncles + (CreatureSync.SaysUncle ? 1 : 0); });
        Check("it stays in the hand", PlayerController.hand.CollectAllCarriedHandles().Count == 1);
        System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        GameObject box = (GameObject)typeof(GATNames).GetField("namingFieldContainer", hidden).GetValue(World.gatNames);
        typeof(GATNames).GetMethod("ShowNamingField", hidden).Invoke(World.gatNames, null);
        Check("the game asks for a name", box.activeSelf);
        yield return Pause(0.2f);
        Check("but not for a friend's pup", !box.activeSelf);
        World.gatNames.SetName(OwnPup(), "Momo");
        S.SendWorld(Protocol.Packet(PacketType.CreatureName).UShort(pup.stableIndex).String("Stolen")); // as a changed game could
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
        yield return Until("~", 90, delegate { return Seen("fuzz_done"); });
        IEnumerator together = TogetherGuest();
        while (together.MoveNext()) yield return null;
        IEnumerator play = PlayGuest();
        while (play.MoveNext()) yield return null;
        IEnumerator hunt = HuntGuest();
        while (hunt.MoveNext()) yield return null;
        IEnumerator family = FamilyGuest();
        while (family.MoveNext()) yield return null;

        Vector3 away = Me + new Vector3(25f, 0f, 10f);
        S.TeleportLocalPlayer(away);
        yield return Pause(1.5f);
        away = Me;
        Handle keeper = OwnPup();
        World.commandOwnershipService.SetCommandLocked(keeper, true);
        yield return Pause(1f);
        Check("the guest locks an own pup", !keeper.isNull && LockedPups() == S.Creatures.PupsOf(1) + 1);
        Signal("guest_before_day");
        yield return Until("~", 30, delegate { return Seen("host_bed"); });
        yield return Until("the host is seen in bed", 10, delegate { return S.People.Find(1).InBed && S.People.Sleepers == 1; });
        yield return GoToBed("guest is in bed");
        yield return Pause(1f);
        Check("the guest's own game does not sleep", GameAccess.IsPlaying);
        yield return Until("~", 90, delegate { return Seen("host_day"); });
        // Read the position until the last moment: on a steep hill players slide.
        yield return Until("new world copy starts", 90, delegate { if (S.State == SessionState.InWorld) away = Me; return S.State == SessionState.Downloading || S.State == SessionState.LoadingWorld; });
        yield return Until("!new world copy is loaded", 60, delegate { return S.State == SessionState.InWorld; });
        yield return Pause(1f);
        Check("guest stays where it was", Vector3.Distance(Me, away) < 4f, Vec(Me) + " vs " + Vec(away));
        yield return Until("day follows the host", 5, delegate { return World.dayManager.Day.ToString() == Value("host_day"); });
        yield return Until("the guest's lock outlives the night", 10, delegate { return LockedPups() == S.Creatures.PupsOf(1) + 1; });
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
        yield return Pause(1f);
        Check("rejoining restores the position", Vector3.Distance(Me, away) < 4f, Vec(Me) + " vs " + Vec(away));
        yield return Until("and the lock of the pup", 10, delegate { return LockedPups() == S.Creatures.PupsOf(1) + 1; });

        // Giving up: first because the player says so, then because the host cannot be reached any more.
        Session.RetryWaits = new[] { 30f };
        Cut();
        yield return Until("a lost connection is noticed", 10, delegate { return S.State == SessionState.Reconnecting; });
        S.Leave();
        yield return Until("!leaving cancels the reconnect", 40, delegate { return S.State == SessionState.Offline && InMenu; });
        yield return Pause(1f);
        S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        yield return Until("!guest joins again", 60, delegate { return S.State == SessionState.InWorld; });
        Session.RetryWaits = new[] { 0.5f, 0.5f };
        _ended = null;
        _unreachable = true;
        Cut();
        yield return Until("the retries end", 60, delegate { return _ended != null && _ended.StartsWith("The connection was lost and could not be restored."); });
        yield return Until("!guest is in the menu after giving up", 40, delegate { return S.State == SessionState.Offline && InMenu; });
        _unreachable = false;
        yield return Pause(1f);
        S.Join("127.0.0.1:" + Port, 0, "secret", out error);
        yield return Until("!guest joins a last time", 60, delegate { return S.State == SessionState.InWorld; });
        _ended = null;
        Signal("guest_back");
        yield return Until("host closing is announced", 15, delegate { return _ended == "The host closed the world."; });
        yield return Until("guest returns to the menu", 40, delegate { return InMenu; });
    }
}
