using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    // The private members behind creatures, tied animals, blueprints, the tutorial and berry bushes.
    internal static partial class GameAccess
    {
        // ---- Orders to pups ----

        private static readonly FieldInfo NamingBox = Field(typeof(GATNames), "namingFieldContainer");
        private static readonly FieldInfo NamingHandle = Field(typeof(GATNames), "_namingHandle");
        private static readonly FieldInfo AttackOrders = Field(typeof(CommandService), "_attack");
        private static readonly FieldInfo AttackCommands = Field(typeof(AttackCommandController), "_sessions");
        private static readonly FieldInfo AttackSessionOf = Field(typeof(GATAttackBehavior.AttackCommand), "session");
        private static readonly FieldInfo AttackSources = Field(typeof(AttackSession), "_sources");

        /// <summary>The pups that attack for the local player, and what they attack.</summary>
        public static void GetAttack(List<Handle> attackers, List<Handle> attacked)
        {
            attackers.Clear();
            attacked.Clear();
            AttackCommandController orders = World.commandService == null ? null : Read<AttackCommandController>(AttackOrders, World.commandService, null);
            List<GATAttackBehavior.AttackCommand> commands = orders == null ? null : Read<List<GATAttackBehavior.AttackCommand>>(AttackCommands, orders, null);
            for (int i = 0; commands != null && i < commands.Count; i++)
            {
                AttackSession session = Read<AttackSession>(AttackSessionOf, commands[i], null);
                if (session == null) continue;
                attacked.Add(session.TargetHandle);
                List<Handle> sources = Read<List<Handle>>(AttackSources, session, null);
                if (sources != null) attackers.AddRange(sources);
            }
        }

        // ---- The voice of pups ----

        private static readonly FieldInfo PupSource = Field(typeof(GATSoundManager), "gatInstanceAudioSourceTemplate");
        private static readonly FieldInfo MouthGroups = Field(typeof(GATSpeechManager), "_audioGroupGlobalIndexLookup");
        private static readonly FieldInfo MovingMouths = Field(typeof(GATSpeechManager), "_pendingNewAnimateMouthInstances");

        /// <summary>The sound source that the game copies for every pup that speaks.</summary>
        public static AudioSource PupSoundSource { get { return World.soundManager == null ? null : Read<AudioSource>(PupSource, World.soundManager, null); } }

        /// <summary>Moves a pup's mouth as if it said something, without a sound.</summary>
        public static void MoveMouth(Handle pup, AudioGroupEnum words)
        {
            if (World.speechManager == null || !World.gat.IsHandleValid(pup)) return;
            Dictionary<AudioGroup, int> groups = Read<Dictionary<AudioGroup, int>>(MouthGroups, World.speechManager, null);
            List<ValueTuple<int, int>> mouths = Read<List<ValueTuple<int, int>>>(MovingMouths, World.speechManager, null);
            AudioGroup group = World.gat.GetTemplateEntries()[World.gat.GetTemplateIndexFromHandle(pup)].template.GetAudioGroup(words);
            int index;
            if (groups != null && mouths != null && group != null && groups.TryGetValue(group, out index)) mouths.Add(new ValueTuple<int, int>(World.gat.HandleToPhysical(pup), index));
        }

        // ---- Creatures stored away ----

        public struct StoredCreature
        {
            public int Template;
            public Vector3 Position;
        }

        private static readonly MethodInfo ReleaseStored = Method(typeof(GATChunkManager), "ReleaseManagedCachedRecord");
        private static readonly MethodInfo ChunkSpawn = Method(typeof(GATChunkManager), "SpawnChunk");
        private static readonly FieldInfo ChunkListener = Field(typeof(GATChunkManager), "chunkChangeListener");

        private static Dictionary<Vector2Int, Dictionary<int, List<GATChunkManager.ChunkCacheRecord>>> Chunks
        {
            get { return Read<Dictionary<Vector2Int, Dictionary<int, List<GATChunkManager.ChunkCacheRecord>>>>(CachedCreatures, World.gatChunkManager, null); }
        }

        /// <summary>The creatures that the game stored away because their chunk is out of view, by handle.</summary>
        public static void GetStoredCreatures(Dictionary<ushort, StoredCreature> into)
        {
            into.Clear();
            var chunks = Chunks;
            if (chunks == null) return;
            foreach (var chunk in chunks.Values)
            {
                foreach (var pair in chunk)
                {
                    for (int i = 0; i < pair.Value.Count; i++)
                    {
                        into[(ushort)(pair.Value[i].packedMetadata & 0xFFFF)] = new StoredCreature
                        {
                            Template = pair.Key,
                            Position = (Vector3)Cell.Unpack(pair.Value[i].packedCellPosition) + new Vector3(0.5f, 0f, 0.5f)
                        };
                    }
                }
            }
        }

        /// <summary>Deletes a creature that is stored away. False when it is not stored (any more).</summary>
        public static bool RemoveStoredCreature(int template, ushort handle)
        {
            var chunks = Chunks;
            if (chunks == null) return false;
            foreach (var chunk in chunks.Values)
            {
                List<GATChunkManager.ChunkCacheRecord> records;
                if (!chunk.TryGetValue(template, out records)) continue;
                for (int i = 0; i < records.Count; i++)
                {
                    if ((ushort)(records[i].packedMetadata & 0xFFFF) != handle) continue;
                    Call(ReleaseStored, World.gatChunkManager, records[i]);
                    records.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        /// <summary>How many chunks around the camera the game shows.</summary>
        public static int ChunkRadius
        {
            get
            {
                CameraChunkChangeListener listener = Read<CameraChunkChangeListener>(ChunkListener, World.gatChunkManager, null);
                return listener == null ? 1 : Mathf.Clamp(Mathf.FloorToInt(listener.chunkRadius), 1, 3);
            }
        }

        /// <summary>Lets the animals of the day appear in a chunk, as if the camera saw it.</summary>
        public static void SpawnChunk(Vector2Int chunk, GATChunkManager.ChunkRuntimeInfo info)
        {
            Call(ChunkSpawn, World.gatChunkManager, chunk, info);
        }

        /// <summary>A cauldron with something in it stands next to this point.</summary>
        public static bool CauldronNear(Vector3 point, float range)
        {
            IDictionary pots = CanShareCauldrons ? Pots : null;
            if (pots == null) return false;
            foreach (object key in pots.Keys)
            {
                Vector3Int cell = (((Vector3Int, BuildPart.Rotation))key).Item1;
                float x = cell.x + 0.5f - point.x, z = cell.z + 0.5f - point.z;
                if (x * x + z * z < range * range && Mathf.Abs(cell.y - point.y) < 2.5f) return true;
            }
            return false;
        }

        // ---- Tied animals ----

        private static readonly FieldInfo Converted = Field(typeof(GATRigidTransformConversion), "convertedRigids");
        private static readonly FieldInfo ConversionSettings = Field(typeof(GATRigidTransformConversion), "conversionSettings");
        private static readonly Type ConvertedType = typeof(GATRigidTransformConversion).GetNestedType("ConvertedRigid", Any);
        private static readonly FieldInfo ConvertedSetting = ConvertedType == null ? null : Field(ConvertedType, "setting");
        private static readonly FieldInfo ConvertedHealth = ConvertedType == null ? null : Field(ConvertedType, "health");

        /// <summary>Items that are tied animals. Keys are the items, values the game's private record.</summary>
        public static IDictionary Conversions
        {
            get { return ConvertedSetting == null || ConvertedHealth == null ? null : Read<IDictionary>(Converted, World.gatRigidTransformConversion, null); }
        }

        public static bool ReadConversion(object record, out int setting, out byte health)
        {
            ConversionSetting[] settings = Read<ConversionSetting[]>(ConversionSettings, World.gatRigidTransformConversion, null);
            setting = settings == null ? -1 : Array.IndexOf(settings, (ConversionSetting)ConvertedSetting.GetValue(record));
            health = (byte)ConvertedHealth.GetValue(record);
            return setting >= 0 && setting < 256;
        }

        /// <summary>Makes an item that another game created from an animal untieable here, too.</summary>
        public static bool SetConversion(RigidTransform body, int setting, byte health)
        {
            IDictionary conversions = Conversions;
            ConversionSetting[] settings = Read<ConversionSetting[]>(ConversionSettings, World.gatRigidTransformConversion, null);
            if (conversions == null || settings == null || setting < 0 || setting >= settings.Length
                || settings[setting] == null || body.Definition != settings[setting].prefab) return false;
            object record = Activator.CreateInstance(ConvertedType, true);
            ConvertedSetting.SetValue(record, settings[setting]);
            ConvertedHealth.SetValue(record, (byte)Mathf.Min(15, health));
            conversions[body] = record;
            return true;
        }

        // ---- Blueprints ----

        private static readonly FieldInfo Blueprints = Field(typeof(BuildPartManager), "blueprintProgress");

        /// <summary>One bit per construction material whose blueprints are unlocked.</summary>
        public static int UnlockedMaterials
        {
            get
            {
                BlueprintProgress progress = Read<BlueprintProgress>(Blueprints, World.buildPartManager, null);
                int mask = 0;
                for (int i = 0; progress != null && i < 31; i++)
                    if (BlueprintProgress.IsDiscoverable((ConstructionMaterial)i) && progress.IsUnlocked((ConstructionMaterial)i)) mask |= 1 << i;
                return mask;
            }
        }

        // ---- Tutorial ----

        private static readonly FieldInfo TutorialSteps = Field(typeof(TutorialManager), "flow");

        /// <summary>The tutorial is the host's: on a guest it would spawn its own chicken and food and block actions.</summary>
        public static void EndTutorial()
        {
            TutorialManager tutorial = World.tutorialManager;
            TutorialFlow flow = Read<TutorialFlow>(TutorialSteps, tutorial, null);
            if (flow == null) return;
            flow.Begin(false);
            tutorial.enabled = false;
        }

        // ---- Berry bushes ----

        private static readonly FieldInfo Bushes = Field(typeof(BerryPickController), "bushes");

        /// <summary>Takes away the box in which the player types a name for the pup in the hand.</summary>
        public static void StopNaming(GATNames names)
        {
            GameObject box = Read<GameObject>(NamingBox, names, null);
            if (box == null || !box.activeSelf || NamingHandle == null) return;
            NamingHandle.SetValue(names, Handle.Null);
            box.SetActive(false);
        }

        /// <summary>The bush with berries that this bush without them was, or null.</summary>
        public static EnvironmentMesh FullBush(EnvironmentMesh picked)
        {
            HandService hand = PlayerController.hand;
            BerryPickController picker = hand == null ? null : hand.GetComponent<BerryPickController>();
            BerryPickController.BerryBushSetting[] bushes = Read<BerryPickController.BerryBushSetting[]>(Bushes, picker, null);
            for (int i = 0; bushes != null && i < bushes.Length; i++) if (bushes[i].pickedBush == picked) return bushes[i].fullBush;
            return null;
        }
    }
}
