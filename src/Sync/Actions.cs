using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Keeps simultaneous actions from duplicating things. Everything a machine changes in one frame carries the same
    /// action number: the removed part and the item it turns into, for example. When the host finds that a guest removed
    /// something another player had already removed, it refuses the whole action, including what arrived before.
    /// </summary>
    internal sealed class Actions
    {
        private const int RecordsPerGuest = 64, EntriesPerRecord = 64, MaxMarks = 2048;
        private const float MarkSeconds = 10f;

        public const int Item = 1, Part = 2, Plan = 3, Prop = 4, Made = 5, Creature = 6;

        public struct Created
        {
            public bool Plan;
            public int Template;
            public Vector3Int Cell;
            public BuildPart.Rotation Rotation;
        }

        /// <summary>An item the action used up, kept so that it can be given back.</summary>
        public struct Used
        {
            public int Prefab;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        /// <summary>A creature the action used up.</summary>
        public struct UsedCreature
        {
            public int Template;
            public Vector3 Position;
        }

        /// <summary>What one action of one guest has created and used up on the host.</summary>
        public sealed class Record
        {
            public int Number;
            public bool Refused;
            public readonly List<int> Items = new List<int>();
            public readonly List<Created> Parts = new List<Created>();
            public readonly List<Used> UsedItems = new List<Used>();
            public readonly List<ushort> Creatures = new List<ushort>();
            public readonly List<UsedCreature> UsedCreatures = new List<UsedCreature>();

            public void Add(int item) { if (Items.Count < EntriesPerRecord) Items.Add(item); }
            public void Add(Created part) { if (Parts.Count < EntriesPerRecord) Parts.Add(part); }
            public void Add(Used item) { if (UsedItems.Count < EntriesPerRecord) UsedItems.Add(item); }
            // Kills and item rain make many creatures at once, so these lists are longer.
            public void AddCreature(ushort id) { if (Creatures.Count < EntriesPerRecord * 4) Creatures.Add(id); }
            public void Add(UsedCreature creature) { if (UsedCreatures.Count < EntriesPerRecord) UsedCreatures.Add(creature); }
        }

        // Who removed (or, for Made, built) something lately.
        private struct Mark { public int Actor; public float Time; }

        private readonly Session _session;
        private readonly Dictionary<int, List<Record>> _guests = new Dictionary<int, List<Record>>();
        private readonly Dictionary<long, Mark> _marks = new Dictionary<long, Mark>();
        private readonly Queue<long> _oldest = new Queue<long>();
        private int _frame = -1, _earlierFrame = -1, _number;

        public Actions(Session session) { _session = session; }

        /// <summary>The number of the local action: all changes of one frame share it.</summary>
        public int Current
        {
            get
            {
                if (Time.frameCount != _frame)
                {
                    _earlierFrame = _frame;
                    _frame = Time.frameCount;
                    _number++;
                }
                return _number;
            }
        }

        /// <summary>The number of the action behind a creature that the game creates or deletes only now.</summary>
        public int Behind
        {
            get
            {
                int number = CreatureRules.ActionBehind(Time.frameCount, _frame, _earlierFrame, _number);
                return number > 0 ? number : Current;
            }
        }

        public static long Key(int kind, uint cell, int template = 0, int rotation = 0)
        {
            return ((long)kind << 56) | ((long)(template & 0xFFFF) << 34) | ((long)(rotation & 3) << 32) | cell;
        }

        public static long ItemKey(int id) { return Key(Item, (uint)id); }

        /// <summary>Host: remembers who did it. Actor 0 means nobody may have it any more.</summary>
        public void Note(long key, int actor)
        {
            if (!_session.IsHost) return;
            if (!_marks.ContainsKey(key))
            {
                if (_oldest.Count >= MaxMarks) _marks.Remove(_oldest.Dequeue());
                _oldest.Enqueue(key);
            }
            _marks[key] = new Mark { Actor = actor, Time = Time.unscaledTime };
        }

        /// <summary>The thing is there again.</summary>
        public void Forget(long key)
        {
            Mark mark;
            if (_marks.TryGetValue(key, out mark)) _marks[key] = new Mark { Actor = mark.Actor, Time = -1e30f };
        }

        /// <summary>True when somebody else did it a moment ago. Without a note the answer is no: when unsure, accept.</summary>
        public bool Taken(long key, int sender)
        {
            Mark mark;
            return _marks.TryGetValue(key, out mark) && mark.Actor != sender && Time.unscaledTime - mark.Time < MarkSeconds;
        }

        public Record Get(int guest, int number)
        {
            List<Record> records;
            if (!_guests.TryGetValue(guest, out records)) _guests[guest] = records = new List<Record>();
            for (int i = records.Count - 1; i >= 0; i--) if (records[i].Number == number) return records[i];
            if (records.Count >= RecordsPerGuest) records.RemoveAt(0);
            Record record = new Record { Number = number };
            records.Add(record);
            return record;
        }

        /// <summary>Host: takes back what the action has created and returns what it has used up, on every machine.</summary>
        public void Refuse(Record record)
        {
            if (!record.Refused) Log.Info("An action of a guest was refused and undone.");
            record.Refused = true;
            for (int i = 0; i < record.Items.Count; i++) _session.Items.Undo(record.Items[i]);
            for (int i = 0; i < record.Parts.Count; i++) _session.Build.Undo(record.Parts[i]);
            for (int i = 0; i < record.UsedItems.Count; i++) _session.Items.GiveBack(record.UsedItems[i]);
            for (int i = 0; i < record.Creatures.Count; i++) _session.Creatures.Undo(record.Creatures[i]);
            for (int i = 0; i < record.UsedCreatures.Count; i++) _session.Creatures.GiveBack(record.UsedCreatures[i]);
            record.Creatures.Clear();
            record.UsedCreatures.Clear();
            record.Items.Clear();
            record.Parts.Clear();
            record.UsedItems.Clear();
        }

        public void Remove(int guest) { _guests.Remove(guest); }

        public void Reset()
        {
            _guests.Clear();
            _marks.Clear();
            _oldest.Clear();
        }
    }
}
