// Checks of the parts that need no running game: the jitter buffer, the short number forms, hostile bytes and the
// UPnP code against tests/fake_igd.py. tests/logic.ps1 builds and runs it.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using FamilyTimeMP;
using UnityEngine;

internal static class Logic
{
    private static int _failed;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failed++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + name + (detail == "" ? "" : "  [" + detail + "]"));
    }

    private static int Main(string[] args)
    {
        Smoothing();
        Ordering();
        Quantization();
        Hostile();
        Cauldrons();
        Creatures();
        PupWalk();
        Families();
        Uncle();
        Fur();
        Router(args[0], args[1]);
        Console.WriteLine(_failed == 0 ? "LOGIC PASSED" : "LOGIC FAILED");
        return _failed == 0 ? 0 : 1;
    }

    // ---- Movement ----

    private const float Speed = 4f;

    // A walk along x. 20 samples a second, delivered in order like TCP does, each 40 to 140 ms late.
    private static void Walk(out List<int> stamps, out List<int> arrivals)
    {
        System.Random random = new System.Random(5);
        stamps = new List<int>();
        arrivals = new List<int>();
        for (int t = 0, last = 0; t < 30000; t += 50)
        {
            last = Math.Max(last, t + 40 + random.Next(0, 101));
            stamps.Add(t);
            arrivals.Add(last);
        }
    }

    private static Vector3 At(int ms) { return new Vector3(Speed * ms / 1000f, 0f, 0f); }

    // Speed on screen compared with the real one, frame by frame at 60 frames a second.
    private static void Measure(Func<int, int, float> show, out float error, out int stutters)
    {
        double sum = 0;
        int frames = 0, previous = 0;
        float before = 0f;
        stutters = 0;
        for (int frame = 0; ; frame++)
        {
            int now = (int)(frame * 1000.0 / 60.0);
            if (now > 29000) break;
            float x = show(now, now - previous);
            if (now > 3000)
            {
                float speed = (x - before) / ((now - previous) / 1000f);
                sum += (speed - Speed) * (speed - Speed);
                frames++;
                if (speed < Speed * 0.5f || speed > Speed * 1.5f) stutters++;
            }
            before = x;
            previous = now;
        }
        error = (float)Math.Sqrt(sum / frames);
    }

    private static void Smoothing()
    {
        List<int> stamps, arrivals;
        Walk(out stamps, out arrivals);

        // What version 1.0.0 did: samples are dated when they arrive and shown 120 ms later.
        List<KeyValuePair<int, Vector3>> old = new List<KeyValuePair<int, Vector3>>();
        int next = 0;
        float error, oldError;
        int stutters, oldStutters;
        Measure(delegate (int now, int dt)
        {
            while (next < stamps.Count && arrivals[next] <= now) old.Add(new KeyValuePair<int, Vector3>(arrivals[next], At(stamps[next++])));
            int time = now - 120;
            while (old.Count > 2 && old[1].Key <= time) old.RemoveAt(0);
            if (old.Count < 2) return old.Count == 0 ? 0f : old[0].Value.x;
            float t = old[1].Key > old[0].Key ? Mathf.Clamp01((time - old[0].Key) / (float)(old[1].Key - old[0].Key)) : 1f;
            return Vector3.Lerp(old[0].Value, old[1].Value, t).x;
        }, out oldError, out oldStutters);

        MotionBuffer buffer = new MotionBuffer();
        int fed = 0;
        Measure(delegate (int now, int dt)
        {
            // The receiver's clock is far from the sender's and wraps around in the middle of the walk.
            int clock = unchecked(int.MaxValue - 15000 + now);
            while (fed < stamps.Count && arrivals[fed] <= now)
            {
                buffer.Add(stamps[fed], unchecked(int.MaxValue - 15000 + arrivals[fed]), At(stamps[fed]), 0f, 0f);
                fed++;
            }
            Vector3 position;
            float yaw, pitch;
            return buffer.Read(clock, dt, 0.12f, out position, out yaw, out pitch) ? position.x : 0f;
        }, out error, out stutters);

        Check("movement is much smoother with jitter", error < oldError * 0.3f && stutters * 5 < oldStutters,
            "speed error " + oldError.ToString("0.00") + " to " + error.ToString("0.00") + " m/s, stuttering frames " + oldStutters + " to " + stutters
            + ", delay " + buffer.Delay.ToString("0") + " ms");
        Check("the delay stays between the setting and 350 ms", buffer.Delay >= 120f && buffer.Delay <= 350f, buffer.Delay.ToString("0"));
    }

    private static void Ordering()
    {
        MotionBuffer b = new MotionBuffer();
        Check("sample is taken", b.Add(1000, 5000, Vector3.zero, 0f, 0f));
        Check("older sample is dropped", !b.Add(950, 5010, Vector3.zero, 0f, 0f) && !b.Add(1000, 5010, Vector3.zero, 0f, 0f));
        Check("invalid numbers are dropped", !b.Add(1100, 5100, new Vector3(float.NaN, 0f, 0f), 0f, 0f)
            && !b.Add(1100, 5100, Vector3.zero, float.PositiveInfinity, 0f) && !b.Add(1100, 5100, Vector3.zero, 0f, float.NaN));
        MotionBuffer wrap = new MotionBuffer();
        wrap.Add(int.MaxValue - 20, 0, Vector3.zero, 0f, 0f);
        Check("a wrapping clock is in order", wrap.Add(unchecked(int.MaxValue - 20 + 50), 50, Vector3.one, 0f, 0f) && wrap.Count == 2);
        // Samples stop: the body goes on for 100 ms at most.
        MotionBuffer dry = new MotionBuffer();
        for (int t = 0; t <= 500; t += 50) dry.Add(t, t, At(t), 0f, 0f);
        Vector3 position = Vector3.zero;
        float yaw, pitch;
        for (int now = 500; now < 3000; now += 16) dry.Read(now, 16f, 0.12f, out position, out yaw, out pitch);
        Check("without samples movement stops", position.x >= At(500).x && position.x <= At(600).x + 0.01f, position.x.ToString("0.00"));
    }

    // ---- Short number forms ----

    private static void Quantization()
    {
        System.Random random = new System.Random(3);
        Func<float, float> any = delegate (float range) { return (float)(random.NextDouble() * 2 - 1) * range; };
        float position = 0f, velocity = 0f;
        double angle = 0;
        for (int i = 0; i < 100000; i++)
        {
            Vector3 p = new Vector3(any(2048f), any(256f), any(2048f)), v = new Vector3(any(50f), any(50f), any(50f));
            float x = any(1f), y = any(1f), z = any(1f), w = any(1f), n = Mathf.Sqrt(x * x + y * y + z * z + w * w);
            if (n < 0.01f) continue;
            Quaternion q = new Quaternion(x / n, y / n, z / n, w / n);
            ByteReader r = new ByteReader(new ByteWriter().CompactPosition(p).CompactRotation(q).CompactVelocity(v).ToArray());
            position = Mathf.Max(position, (r.CompactPosition() - p).magnitude);
            Quaternion got = r.CompactRotation();
            double dot = Math.Abs((double)got.x * q.x + (double)got.y * q.y + (double)got.z * q.z + (double)got.w * q.w)
                / Math.Sqrt((double)got.x * got.x + (double)got.y * got.y + (double)got.z * got.z + (double)got.w * got.w)
                / Math.Sqrt((double)q.x * q.x + (double)q.y * q.y + (double)q.z * q.z + (double)q.w * q.w);
            angle = Math.Max(angle, 2 * Math.Acos(Math.Min(1.0, dot)) * 180 / Math.PI);
            velocity = Mathf.Max(velocity, (r.CompactVelocity() - v).magnitude);
        }
        Check("item positions within 5 mm", position < 0.005f, (position * 1000f).ToString("0.00") + " mm");
        Check("rotations within 0.5 degrees", angle < 0.5, angle.ToString("0.000") + " degrees");
        Check("velocities within 1 cm/s", velocity < 0.01f, (velocity * 100f).ToString("0.00") + " cm/s");
        ByteWriter still = new ByteWriter().CompactVelocity(Vector3.zero);
        Check("no velocity is one byte", still.Length == 1, still.Length + " bytes");
    }

    private static void Hostile()
    {
        System.Random random = new System.Random(11);
        int refused = 0;
        bool sane = true;
        for (int i = 0; i < 100000; i++)
        {
            byte[] data = new byte[random.Next(0, 24)];
            random.NextBytes(data);
            ByteReader r = new ByteReader(data);
            try
            {
                Vector3 p = r.CompactPosition();
                Quaternion q = r.CompactRotation();
                Vector3 v = r.CompactVelocity();
                float sum = p.x + p.y + p.z + q.x + q.y + q.z + q.w + v.x + v.y + v.z;
                sane &= !float.IsNaN(sum) && !float.IsInfinity(sum) && v.magnitude <= 100.01f;
            }
            catch (InvalidDataException) { refused++; }
        }
        Check("random bytes give finite values or are refused", sane && refused > 0, refused + " refused");
    }

    // ---- Cauldrons ----

    private static Pot Soup(bool water, bool wood, int servings, params int[] counts)
    {
        return new Pot { Recipe = 1, Water = water, Wood = wood, Servings = servings, Counts = counts };
    }

    private static bool Gives(Pot host, Pot before, Pot after, bool additive, Pot wanted)
    {
        return StationMath.Merge(host, before, after, additive, new[] { 3, 2 }, 5).Same(wanted);
    }

    private static void Cauldrons()
    {
        Pot wet = Soup(true, false, 0, 0, 0), one = Soup(true, false, 0, 1, 0);
        Check("two players adding at once both count", Gives(one, wet, one, true, Soup(true, false, 0, 2, 0)));
        Check("what both games saw happen counts once", Gives(one, wet, one, false, one));
        Check("water and firewood added apart both stay", Gives(wet, Soup(false, false, 0, 0, 0), Soup(false, true, 0, 0, 0), true, Soup(true, true, 0, 0, 0)));
        Check("too much is cut off", Gives(Soup(true, true, 0, 3, 1), wet, Soup(true, false, 0, 2, 0), true, Soup(true, true, 0, 3, 1)));
        Pot half = Soup(true, true, 0, 3, 0), other = Soup(true, true, 0, 0, 2);
        Check("two halves of a recipe make a full pot", Gives(half, Soup(true, true, 0, 0, 0), other, true, Soup(true, true, 5, 3, 2)));
        Pot full = Soup(true, true, 3, 3, 2), less = Soup(true, true, 2, 3, 2);
        Check("two portions taken at once are both gone", Gives(less, full, less, true, Soup(true, true, 1, 3, 2)));
        Pot last = Soup(true, true, 1, 3, 2), empty = Soup(false, false, 0, 0, 0);
        Check("the last portion empties the cauldron", Gives(last, last, empty, true, empty));
        Check("portions never go below zero", Gives(empty, last, empty, true, empty));
        Pot fish = new Pot { Recipe = 3, Water = true, Counts = new[] { 1, 0 } };
        Check("another recipe starts over", Gives(Soup(true, false, 0, 2, 1), Soup(true, false, 0, 2, 1), fish, true, fish));
        Pot stale = new Pot { Recipe = 3, Water = true, Counts = new[] { 2, 0 } };
        Check("counts for a recipe that is gone are ignored", Gives(one, fish, stale, true, one));
    }

    // ---- UPnP ----

    // A friend's pup rests, walks 10 m at 4 m/s, and rests again. Positions come 5 times a second in steps of 1/16 m,
    // each 40 to 140 ms late, and as in the game nothing is sent for a resting pup but a repeat every 0.9 seconds.
    private static void PupWalk()
    {
        System.Random random = new System.Random(8);
        Func<int, float> real = delegate (int t) { return Mathf.Clamp((t - 3000) * 0.004f, 0f, 10f); };
        PupPath path = new PupPath();
        float x = 0f, oldX = 0f, target = 0f, before = 0f, oldBefore = 0f, jump = 0f, oldJump = 0f, worst = 0f, back = 0f, pushed = 0f, sent = -1f, change = 0f, speed = 0f;
        int arrival = 0, sentAt = 0, writes = 0, resting = 0;
        List<KeyValuePair<int, KeyValuePair<int, float>>> wire = new List<KeyValuePair<int, KeyValuePair<int, float>>>();
        for (int now = 0; now < 12000; now += 16)
        {
            if (now % 208 == 0)
            {
                float p = Mathf.Round(real(now) * 16f) / 16f;
                if (p != sent || now - sentAt >= 900)
                {
                    sent = p;
                    sentAt = now;
                    arrival = Math.Max(arrival, now + 40 + random.Next(0, 101));
                    wire.Add(new KeyValuePair<int, KeyValuePair<int, float>>(arrival, new KeyValuePair<int, float>(now, p)));
                }
            }
            while (wire.Count > 0 && wire[0].Key <= now)
            {
                target = wire[0].Value.Value;
                path.Add(1, wire[0].Value.Key, now, new Vector3(target, 0f, 0f), 90f);
                // Before: half of the error, every time a position came.
                if (Math.Abs(target - oldX) > 0.4f) oldX += (target - oldX) * 0.5f;
                wire.RemoveAt(0);
            }
            if (now == 9008) x += 0.5f; // somebody ran into it
            path.Play(now, 0.016f);
            bool follows = path.Follow(0.016f, new Vector3(x, 0f, 0f), 0f);
            if (follows) x = path.Shown.x;
            if (follows) writes++;
            if (now < 2900 && follows) resting++;
            if (now > 9008 && now < 9200) pushed = Mathf.Max(pushed, Math.Abs(x - before));
            else if (now != 9008)
            {
                jump = Mathf.Max(jump, Math.Abs(x - before));
                back = Mathf.Max(back, before - x);
                worst = Mathf.Max(worst, Math.Abs(real(now - 450) - x));
            }
            if (now > 3800 && now < 5400) change = Mathf.Max(change, Math.Abs((x - before) / 0.016f - speed));
            speed = (x - before) / 0.016f;
            oldJump = Mathf.Max(oldJump, Math.Abs(oldX - oldBefore));
            before = x;
            oldBefore = oldX;
        }
        Check("a friend's pup walks without jumps", jump < 0.1f && oldJump > 0.35f, "largest step in a frame " + oldJump.ToString("0.00") + " to " + jump.ToString("0.00") + " m");
        Check("its speed changes gently", change < 1f, change.ToString("0.00") + " m/s from frame to frame");
        Check("it stays on the way of its owner's game", worst < 0.8f && back < 0.08f, worst.ToString("0.00") + " m, back " + back.ToString("0.00"));
        Check("a pup that was pushed walks back", Math.Abs(x - 10f) < 0.05f && pushed < 0.15f, x.ToString("0.00") + ", step " + pushed.ToString("0.00"));
        Check("a resting pup costs nothing", resting == 0 && writes < 350 && !path.IsFollowing, writes + " frames written");
        path.Add(1, 20000, 20000, new Vector3(60f, 0f, 0f), 0f);
        path.Play(20016, 0.016f);
        Check("a pup that was carried off is there at once", path.Follow(0.016f, new Vector3(10f, 0f, 0f), 0f) && path.Shown.x > 59f);
    }

    private static void Families()
    {
        Check("an owner leads their pups", CreatureRules.MayLeadPup(true, false, false, false));
        Check("a pup of someone else cannot be led", !CreatureRules.MayLeadPup(false, false, false, false));
        Check("everybody may pick a pup up", CreatureRules.MayLeadPup(false, true, false, false));
        Check("and put it down where they are", CreatureRules.MayLeadPup(false, false, true, false));
        Check("nobody takes a pup out of a hand", !CreatureRules.MayLeadPup(true, true, false, true));
        Check("a pup says uncle to others only", CreatureRules.SaysUncle(3, 1) && CreatureRules.SaysUncle(1, 3) && !CreatureRules.SaysUncle(3, 3) && !CreatureRules.SaysUncle(0, 3));

        var pups = new List<FamilyBook.Pup> { new FamilyBook.Pup { Handle = 5 }, new FamilyBook.Pup { Handle = 65000, Locked = true } };
        var families = new Dictionary<string, List<FamilyBook.Pup>> { { "aa", pups }, { "bb", new List<FamilyBook.Pup>() } };
        var read = FamilyBook.Read(FamilyBook.Write(families));
        Check("owners of pups survive a save", read.Count == 2 && read["aa"].Count == 2 && read["aa"][1].Handle == 65000 && read["bb"].Count == 0);
        Check("and so do the locks they set", read["aa"][1].Locked && !read["aa"][0].Locked);
        Check("a world without friends has an empty book", FamilyBook.Read(FamilyBook.Write(null)).Count == 0);
        Check("a book of a newer version is left alone", FamilyBook.Read(new byte[] { 9, 1, 0 }).Count == 0);
    }

    // ---- "Uncle" ----

    // The three clips as one steady tone, played into the filters as the game does it.
    private static float[] SayUncle(int rate, float tempo, int block, int channels)
    {
        float[] word = new float[rate];
        foreach (UncleWord.Part part in UncleWord.Parts)
        {
            UncleWord.Voice voice = new UncleWord.Voice(part, rate, tempo, 1f);
            for (int at = 0; at + block <= word.Length; at += block)
            {
                float[] data = new float[block * channels];
                for (int i = 0; i < data.Length; i++) data[i] = 0.5f * (float)Math.Sin((at + i / channels) * 1200.0 * 6.2831853 / rate);
                voice.Shape(data, channels);
                for (int i = 0; i < block; i++) word[at + i] += data[i * channels + channels - 1];
            }
        }
        return word;
    }

    private static bool Silent(float[] word, int rate, float from, float to)
    {
        for (int i = (int)(from * rate); i < (int)(to * rate); i++) if (Math.Abs(word[i]) > 0.0001f) return false;
        return true;
    }

    private static void Uncle()
    {
        foreach (UncleWord.Part part in UncleWord.Parts)
        {
            Check(part.Clip + " starts inside its clip", part.From - part.At * part.Speed >= -0.0005f && part.To < part.ClipSeconds);
            Check(part.Clip + " ends before the word is cut off", part.At + part.Seconds < UncleWord.Seconds);
        }
        foreach (int rate in new[] { 44100, 48000 })
        {
            float[] word = SayUncle(rate, 1f, 1024, 2);
            Check("the word is heard at " + rate, !Silent(word, rate, 0.02f, 0.15f) && !Silent(word, rate, 0.205f, 0.23f) && !Silent(word, rate, 0.26f, 0.4f));
            Check("there is a gap before the k at " + rate, Silent(word, rate, 0.17f, 0.203f));
            Check("it is quiet afterwards at " + rate, Silent(word, rate, UncleWord.Seconds, 0.95f));
        }
        float[] small = SayUncle(48000, 1f, 256, 1), large = SayUncle(48000, 1f, 1024, 2);
        float difference = 0f;
        for (int i = 0; i < 40000; i++) difference = Math.Max(difference, Math.Abs(small[i] - large[i]));
        Check("the size of the sound blocks does not matter", difference < 0.001f);
        Check("a faster word is shorter", Silent(SayUncle(48000, 1.05f, 512, 2), 48000, UncleWord.Seconds / 1.05f, 0.9f));
        Check("the sound card is recognized", UncleWord.Rate(47100f) == 48000 && UncleWord.Rate(44800f) == 44100 && UncleWord.Rate(97000f) == 96000 && UncleWord.Rate(20000f) == 0);
    }

    // ---- Wolf Mama's fur ----

    private static void Fur()
    {
        Color32[] p = new Color32[100 * 100];
        for (int i = 0; i < p.Length; i++) p[i] = new Color32(36, 36, 36, 255);
        p[20 * 100 + 41] = new Color32(255, 237, 222, 255);
        FurColor.Apply(p, 100, 100, new Color(0.72f, 0.22f, 0.2f));
        Color32 tail = p[20 * 100 + 40];
        Check("tail and ears get the color of the player", tail.r > 110 && tail.r > tail.g * 2);
        Check("skin stays", p[20 * 100 + 41].g == 237);
        int changed = 0;
        for (int i = 0; i < p.Length; i++) if (p[i].r != 36 && p[i].r != 255) changed++;
        Check("her hair, body and mouths stay", changed > 50 && changed < 200);
    }

    // ---- Creatures ----

    private static void Creatures()
    {
        Check("a kill the player made counts", CreatureRules.KillIsReal(false, true, false, false) && CreatureRules.KillIsReal(false, false, true, false));
        Check("a kill only the guest's game made does not", !CreatureRules.KillIsReal(false, false, false, false));
        Check("a pup is never killed by a guest's own game", !CreatureRules.KillIsReal(true, true, true, false));
        Check("what goes into a cauldron counts", CreatureRules.KillIsReal(true, false, false, true));
        Check("a free id is the handle itself", CreatureRules.FreeId(7, delegate (ushort id) { return false; }) == 7);
        Check("a taken id is not used twice", CreatureRules.FreeId(7, delegate (ushort id) { return id == 7 || id == 8; }) == 9);
        Check("the number for no id is skipped", CreatureRules.FreeId(CreatureRules.NoId, delegate (ushort id) { return false; }) != CreatureRules.NoId);
        Check("a change seen a frame later keeps its action", CreatureRules.ActionBehind(10, 9, 5, 3) == 3 && CreatureRules.ActionBehind(10, 10, 9, 4) == 3);
        Check("an old action is not reused", CreatureRules.ActionBehind(100, 9, 5, 3) == 0);
        Check("what a player moves is sent more often than what rests", CreatureRules.Repeat(true) < CreatureRules.ClaimSeconds && CreatureRules.Repeat(false) > CreatureRules.Repeat(true));

        Pot three = Soup(true, true, 3, 3, 2), two = Soup(true, true, 2, 3, 2), none = Soup(false, false, 0, 0, 0);
        Check("a portion taken is counted", StationMath.Taken(three, two) == 1);
        Check("an emptied cauldron counts its portions", StationMath.Taken(three, none) == 3);
        Check("adding is not taking", StationMath.Taken(two, three) == 0);
        Check("a portion that is still there is not missing", StationMath.Missing(two, three, two) == 0);
        Check("the last portion can only be taken once", StationMath.Missing(none, Soup(true, true, 1, 3, 2), none) == 1);
    }

    private static void Router(string python, string script)
    {
        string status, log = Ask(python, script, "ok", 18911, out status);
        Check("router opens the port", status == "Router: port 17777 is open. Friends outside use 203.0.113.7.", status);
        Check("with a lease, for this computer, TCP only", log.Contains("<NewLeaseDuration>3600<") && log.Contains("<NewInternalClient>127.0.0.1<")
            && log.Contains("<NewProtocol>TCP<") && log.Contains("<NewExternalPort>17777<"));
        Check("stopping removes the opening", log.Contains("DeletePortMapping "));
        log = Ask(python, script, "taken", 18912, out status);
        Check("a taken port is said in plain words", status.Contains("another device already uses it") && !log.Contains("DeletePortMapping"), status);
        log = Ask(python, script, "elsewhere", 18913, out status);
        Check("a reply that points elsewhere is ignored", status.StartsWith("Router: no answer") && log == "", status);
    }

    private static string Ask(string python, string script, string mode, int fake, out string status)
    {
        string log = Path.GetTempFileName();
        ProcessStartInfo info = new ProcessStartInfo(python, "\"" + script + "\" " + fake + " \"" + log + "\" " + mode);
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        Process router = Process.Start(info);
        try
        {
            router.StandardOutput.ReadLine(); // "ready"
            Upnp.TestGateway = new IPEndPoint(IPAddress.Loopback, fake);
            Upnp upnp = new Upnp(17777);
            Stopwatch time = Stopwatch.StartNew();
            while (upnp.Status == "" && time.ElapsedMilliseconds < 15000) System.Threading.Thread.Sleep(50);
            status = upnp.Status;
            upnp.Stop();
            upnp.Wait(5000);
            return File.ReadAllText(log);
        }
        finally
        {
            router.Kill();
            router.WaitForExit();
            File.Delete(log);
        }
    }
}
