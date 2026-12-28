using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    // The private members behind stations, doors, the blueprint preview and the hands.
    internal static partial class GameAccess
    {
        private static object Call(MethodInfo method, object target, params object[] arguments)
        {
            return method == null || target == null ? null : method.Invoke(target, arguments);
        }

        // ---- Cauldrons ----

        private static readonly FieldInfo PotStates = Field(typeof(CauldronLogicManager), "states");
        private static readonly MethodInfo PotCommit = Method(typeof(CauldronLogicManager), "TryCommitState");
        private static readonly MethodInfo PotEffects = Method(typeof(CauldronLogicManager), "PlayStateChangeEffects");
        private static readonly MethodInfo PotIngredients = Method(typeof(CauldronLogicManager), "GetIngredients");
        private static readonly MethodInfo PotStarting = Method(typeof(CauldronLogicManager), "GetStartingServingCount");
        private static readonly Type PotType = typeof(CauldronLogicManager).GetNestedType("CauldronState", Any);
        private static readonly FieldInfo PotRecipe = PotField("recipe"), PotWater = PotField("hasWater"), PotWood = PotField("hasFirewood"),
            PotCounts = PotField("ingredientCounts"), PotLeft = PotField("servingCount");
        private static FieldInfo _ingredientCount;

        private static FieldInfo PotField(string name) { return PotType == null ? null : Field(PotType, name); }

        public static bool CanShareCauldrons
        {
            get
            {
                return PotStates != null && PotCommit != null && PotEffects != null && PotIngredients != null && PotStarting != null
                    && PotRecipe != null && PotWater != null && PotWood != null && PotCounts != null && PotLeft != null;
            }
        }

        /// <summary>Keys are (cell, rotation), values the game's private state.</summary>
        public static IDictionary Pots { get { return Read<IDictionary>(PotStates, World.cauldronLogicManager, null); } }

        public static Pot ReadPot(object state)
        {
            int[] counts = (int[])PotCounts.GetValue(state);
            return new Pot
            {
                Recipe = (byte)PotRecipe.GetValue(state), Water = (bool)PotWater.GetValue(state), Wood = (bool)PotWood.GetValue(state),
                Servings = (int)PotLeft.GetValue(state), Counts = counts == null ? null : (int[])counts.Clone()
            };
        }

        /// <summary>How many of each ingredient a recipe needs. Null for a number that is no recipe.</summary>
        public static int[] PotNeeds(byte recipe)
        {
            if (!Enum.IsDefined(PotRecipe.FieldType, recipe)) return null;
            IList list = (IList)Call(PotIngredients, World.cauldronLogicManager, Enum.ToObject(PotRecipe.FieldType, recipe));
            int[] need = new int[list == null ? 0 : list.Count];
            for (int i = 0; i < need.Length; i++)
            {
                if (_ingredientCount == null) _ingredientCount = Field(list[i].GetType(), "count");
                need[i] = Read(_ingredientCount, list[i], 0);
            }
            return need;
        }

        public static int PotMaxServings(byte recipe)
        {
            object servings = Call(PotStarting, World.cauldronLogicManager, Enum.ToObject(PotRecipe.FieldType, recipe));
            return servings == null ? 0 : (int)servings;
        }

        /// <summary>Stores a state with the game's own method, which also swaps the visible part, and plays its effects.</summary>
        public static bool SetPot(Vector3Int cell, BuildPart.Rotation rotation, BuildPart current, Pot pot, Pot old)
        {
            object state = Activator.CreateInstance(PotType);
            PotRecipe.SetValue(state, Enum.ToObject(PotRecipe.FieldType, pot.Recipe));
            PotWater.SetValue(state, pot.Water);
            PotWood.SetValue(state, pot.Wood);
            PotLeft.SetValue(state, pot.Servings);
            PotCounts.SetValue(state, pot.Counts == null ? new int[0] : (int[])pot.Counts.Clone());
            object key = (cell, rotation);
            if (!(bool)PotCommit.Invoke(World.cauldronLogicManager, new[] { key, current, state })) return false;
            PotEffects.Invoke(World.cauldronLogicManager, new[] { key, current, state, pot.Water && !old.Water, (object)(pot.Wood && !old.Wood) });
            return true;
        }

        public static BuildPart[] PotParts()
        {
            return Parts(typeof(CauldronLogicManager), World.cauldronLogicManager, "baseState", "waterState", "firewoodState",
                "waterFirewoodState", "chickenSoupState", "porkBrothState", "fishStewState", "pumpkinPotionState");
        }

        private static BuildPart[] Parts(Type type, object manager, params string[] names)
        {
            List<BuildPart> parts = new List<BuildPart>();
            for (int i = 0; i < names.Length; i++)
            {
                BuildPart part = Read<BuildPart>(Field(type, names[i]), manager, null);
                if (part != null) parts.Add(part);
            }
            return parts.ToArray();
        }

        // ---- Wells ----

        private static readonly FieldInfo WellStates = Field(typeof(WaterWellLogicManager), "wellStates");
        private static readonly FieldInfo WellCells = Field(typeof(WaterWellLogicManager), "activeWellCells");
        private static readonly FieldInfo WellCapacity = Field(typeof(WaterWellLogicManager), "sharedCapacity");
        private static readonly MethodInfo WellSetCapacity = Method(typeof(WaterWellLogicManager), "SetSharedCapacity");
        private static readonly MethodInfo WellRebuild = Method(typeof(WaterWellLogicManager), "RebuildActiveWellData");
        private static readonly Type WellType = typeof(WaterWellLogicManager).GetNestedType("WaterWellState", Any);
        private static readonly FieldInfo WellPosition = WellType == null ? null : Field(WellType, "gridPosition");
        private static readonly FieldInfo WellMode = WellType == null ? null : Field(WellType, "mode");

        public static bool CanShareWells
        {
            get
            {
                return WellStates != null && WellCells != null && WellCapacity != null && WellSetCapacity != null && WellRebuild != null
                    && WellPosition != null && WellMode != null;
            }
        }

        /// <summary>Keys are (x, z), values the game's private state.</summary>
        public static IDictionary Wells { get { return Read<IDictionary>(WellStates, World.waterWellLogicManager, null); } }

        public static void ReadWell(object state, out Vector3Int cell, out byte mode)
        {
            cell = (Vector3Int)WellPosition.GetValue(state);
            mode = (byte)WellMode.GetValue(state);
        }

        public static float WellWater { get { return Read(WellCapacity, World.waterWellLogicManager, 0f); } }

        public static void SetWellWater(float amount) { Call(WellSetCapacity, World.waterWellLogicManager, amount); }

        public static void SetWellMode(Vector3Int cell, byte mode)
        {
            IDictionary wells = Wells;
            HashSet<Vector2Int> active = Read<HashSet<Vector2Int>>(WellCells, World.waterWellLogicManager, null);
            if (wells == null || active == null) return;
            object state = Activator.CreateInstance(WellType);
            WellPosition.SetValue(state, cell);
            WellMode.SetValue(state, Enum.ToObject(WellMode.FieldType, mode));
            Vector2Int key = new Vector2Int(cell.x, cell.z);
            wells[key] = state;
            active.Add(key);
            Call(WellRebuild, World.waterWellLogicManager);
        }

        public static BuildPart[] WellParts()
        {
            return Parts(typeof(WaterWellLogicManager), World.waterWellLogicManager, "fullWellState", "emptyWellState");
        }

        // ---- Doors ----

        private static readonly FieldInfo LogicManagers = Field(typeof(BuildPartManager), "logicManagers");
        private static readonly FieldInfo Transitions = Field(typeof(BuildPartManager), "m_transitionIdByPlacement");
        private static readonly FieldInfo DoorPairs = Field(typeof(DoorLogicManager), "pairs");

        public static List<DoorBuildPartPair> Doors()
        {
            List<DoorBuildPartPair> pairs = new List<DoorBuildPartPair>();
            LogicManagerBase[] managers = Read<LogicManagerBase[]>(LogicManagers, World.buildPartManager, null);
            for (int i = 0; managers != null && i < managers.Length; i++)
            {
                DoorBuildPartPair[] found = managers[i] is DoorLogicManager ? Read<DoorBuildPartPair[]>(DoorPairs, managers[i], null) : null;
                if (found != null) pairs.AddRange(found);
            }
            return pairs;
        }

        /// <summary>A door is swinging there: the part is only a stand-in and will come back.</summary>
        public static bool InTransition(Vector3Int cell, BuildPart.Rotation rotation)
        {
            IDictionary transitions = Read<IDictionary>(Transitions, World.buildPartManager, null);
            return transitions != null && transitions.Contains(Cell.Pack(cell) | ((ulong)(uint)rotation << 32));
        }

        // ---- Blueprint preview ----

        private static readonly FieldInfo PreviewResolved = Field(typeof(BlueprintTool), "hasResolvedPlacement");
        private static readonly FieldInfo PreviewCell = Field(typeof(BlueprintTool), "lastPlaceableCell");
        private static readonly FieldInfo PreviewPart = Field(typeof(BlueprintTool), "_currentBuildPartIndex");
        private static readonly FieldInfo PreviewHidden = Field(typeof(BlueprintTool), "_previewHiddenUntilLook");
        private static readonly FieldInfo PreviewMaterial = Field(typeof(BlueprintTool), "buildPlanPreviewMaterial");
        private static readonly FieldInfo StencilMaterial = Field(typeof(BlueprintTool), "buildPlanStencilMaterial");

        /// <summary>What the local player is about to place, while holding the blueprint tool.</summary>
        public static bool TryGetPreview(PlayerController player, out int template, out Vector3Int cell, out BuildPart.Rotation rotation)
        {
            template = -1;
            cell = default(Vector3Int);
            rotation = BuildPart.Rotation.R_0;
            BlueprintTool tool = player == null ? null : player.CurrentTool as BlueprintTool;
            if (tool == null || !Read(PreviewResolved, tool, false) || Read(PreviewHidden, tool, false)) return false;
            template = Read(PreviewPart, tool, -1);
            cell = Read(PreviewCell, tool, default(Vector3Int));
            rotation = tool.SelectedRotation;
            return template >= 0;
        }

        /// <summary>The materials of the game's own preview, also while another tool is held.</summary>
        public static bool TryGetPreviewMaterials(out Material preview, out Material stencil)
        {
            preview = stencil = null;
            PlayerController player = World.playerController;
            if (player == null || player.Tools == null) return false;
            for (int i = 0; i < player.Tools.Count; i++)
            {
                BlueprintTool tool = player.Tools[i] as BlueprintTool;
                if (tool == null) continue;
                preview = Read<Material>(PreviewMaterial, tool, null);
                stencil = Read<Material>(StencilMaterial, tool, null);
            }
            return preview != null && stencil != null;
        }

        // ---- Hands ----

        private static readonly MethodInfo Grab = Method(typeof(HandService), "GrabRigid");

        /// <summary>Puts an item into the free hand, the way the game does. False when the game does not allow it.</summary>
        public static bool TryHold(HandService hand, RigidTransform body)
        {
            // Without carry info the game drags an item over the ground instead of holding it.
            if (Grab == null || hand == null || hand.IsHandCarrying || !body.IsAlive || body.HandCarryInfo == null) return false;
            Grab.Invoke(hand, new object[] { body, null });
            return ReferenceEquals(hand.HandCarriedRigid, body);
        }
    }
}
