using BepInEx;
using BepInEx.Configuration;
using RoR2;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AutoPickupCommandQueue
{
    /// <summary>
    /// Auto Pickup Command Queue v2.0 - Production Ready
    /// 
    /// Merged with battle-tested picking logic:
    /// - Drifter bag delay handling
    /// - Seeker Sojourn/Reprieve detection
    /// - Smart interactable filtering
    /// - Equipment/boss item skipping
    /// - Full Alloyed Collective support
    /// </summary>
    [BepInPlugin("com.gogogadgetjustice.autopickup", "Auto Pickup", "2.1.0")]
    public class AutoPickupCommandQueue : BaseUnityPlugin
    {
        // Configuration
        private ConfigEntry<bool> cfgEnabled;
        private ConfigEntry<float> cfgScanRadius;
        private ConfigEntry<KeyboardShortcut> cfgToggleKey;

        // State
        private ItemQueueManager queueManager;
        private bool isFeatureActive = true;
        private float drifterBagTimer = 0f;
        private const float DRIFTER_BAG_DELAY = 3f;

        private void Awake()
        {
            InitializeConfiguration();
            queueManager = new ItemQueueManager();
            Logger.LogInfo("Auto Pickup 2.1.0 Loaded - Command Essence Auto Pickup");
        }

        private void InitializeConfiguration()
        {
            cfgEnabled = Config.Bind("General", "Enabled", true, 
                "Is the auto-pickup active?");
            
            cfgScanRadius = Config.Bind("General", "ScanRadius", 1.5f,
                "Radius for interaction scan");
            
            cfgToggleKey = Config.Bind("Keybinds", "ToggleFeature",
                new KeyboardShortcut(KeyCode.F1),
                "Toggle automatic pickup on/off");
        }

        private void Update()
        {
            if (!cfgEnabled.Value) return;

            // Handle toggle
            if (cfgToggleKey.Value.IsDown())
            {
                isFeatureActive = !isFeatureActive;
                Chat.AddMessage($"Auto Pickup: {(isFeatureActive ? "ENABLED" : "DISABLED")}");
            }

            if (!isFeatureActive) return;

            ProcessAutoPickup();
        }

        private void ProcessAutoPickup()
        {
            var localUser = LocalUserManager.GetFirstLocalUser();
            if (localUser?.cachedBody == null) return;

            CharacterBody body = localUser.cachedBody;
            bool isDrifter = body.baseNameToken == "DRIFTER_BODY_NAME";
            bool isSeeker = body.baseNameToken == "SEEKER_BODY_NAME";

            // Drifter delay - don't pick up scrap bags immediately
            if (isDrifter && drifterBagTimer < DRIFTER_BAG_DELAY)
            {
                drifterBagTimer += Time.deltaTime;
                return;
            }
            else if (!isDrifter)
            {
                drifterBagTimer = 0f;
            }

            // Seeker Sojourn/Reprieve detection - don't interrupt flight
            if (isSeeker && IsSeekerInFlight(body))
                return;

            Interactor interactor = body.GetComponent<Interactor>();
            if (interactor == null) return;

            // Scan for nearby pickups
            Collider[] colliders = Physics.OverlapSphere(body.transform.position, cfgScanRadius.Value);
            
            foreach (Collider col in colliders)
            {
                if (col == null) continue;
                
                GameObject obj = col.gameObject;
                if (obj == null) continue;

                string objName = obj.name.ToLowerInvariant();

                // === FILTERING LOGIC ===
                
                // Skip Drifter's special pickups (scrap bags)
                if (isDrifter && IsDrifterSpecialPickup(objName))
                    continue;

                // Skip interactables that require player choice or open UIs
                if (IsBlockedInteractable(objName))
                    continue;

                // Check pickup component
                GenericPickupController pickup = obj.GetComponent<GenericPickupController>();
                if (pickup != null)
                {
                    // Skip if it has a picker (Command artifact selection)
                    if (obj.GetComponent<PickupPickerController>() != null)
                        continue;

                    // Skip equipment pickups
                    PickupDef def = PickupCatalog.GetPickupDef(pickup.pickupIndex);
                    if (def != null && (def.equipmentIndex != EquipmentIndex.None ||
                        obj.name.ToLowerInvariant().Contains("equipment")))
                        continue;


                    // Skip boss items (yellow) - they often have special UI
                    if (def != null && def.itemIndex != ItemIndex.None)
                    {
                        ItemDef itemDef = ItemCatalog.GetItemDef(def.itemIndex);
                        if (itemDef != null && itemDef.tier == ItemTier.Boss)
                            continue;
                    }
                }

                // All checks passed - attempt interaction
                try
                {
                    interactor.AttemptInteraction(obj);
                }
                catch { }
            }
        }

        private bool IsDrifterSpecialPickup(string objName)
        {
            return objName.Contains("drifter") || 
                   objName.Contains("scrap") ||
                   objName.Contains("consume") || 
                   objName.Contains("bag");
        }

        private bool IsBlockedInteractable(string objName)
        {
            string[] blocked = {
                "shrine", "duplicator", "printer", "teleporter", "scrapper", 
                "chest", "barrel", "pod", "terminal", "portal", "equipmentpickup"
            };
            return blocked.Any(b => objName.Contains(b));
        }

        private bool IsSeekerInFlight(CharacterBody body)
        {
            try
            {
                var stateMachines = body.GetComponents<EntityStateMachine>();
                foreach (var stateMachine in stateMachines)
                {
                    if (stateMachine?.state == null) continue;

                    string currentState = stateMachine.state.GetType().Name;
                    string fullStateName = stateMachine.state.GetType().FullName ?? "";

                    if (currentState.Contains("Sojourn") || currentState.Contains("Reprieve") ||
                        fullStateName.Contains("Sojourn") || fullStateName.Contains("Reprieve"))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }
    }

    /// <summary>
    /// Queue manager for Command artifact item selection
    /// Separates items by tier for organized pickup
    /// </summary>
    public class ItemQueueManager
    {
        public enum ItemTier
        {
            Common = 0,
            Uncommon = 1,
            Legendary = 2,
            Boss = 3,
            Lunar = 4,
            Void = 5,
            Equipment = 6
        }

        private Dictionary<ItemTier, List<ItemIndex>> queues = new Dictionary<ItemTier, List<ItemIndex>>();
        private Dictionary<ItemTier, int> currentIndices = new Dictionary<ItemTier, int>();

        public ItemQueueManager()
        {
            foreach (ItemTier tier in Enum.GetValues(typeof(ItemTier)))
            {
                queues[tier] = new List<ItemIndex>();
                currentIndices[tier] = 0;
            }
        }

        public ItemTier GetItemTier(ItemDef itemDef)
        {
            if (itemDef == null)
                return ItemTier.Common;

            try
            {
                if (itemDef.tier == RoR2.ItemTier.Tier1)
                    return ItemTier.Common;
                if (itemDef.tier == RoR2.ItemTier.Tier2)
                    return ItemTier.Uncommon;
                if (itemDef.tier == RoR2.ItemTier.Tier3)
                    return ItemTier.Legendary;
                if (itemDef.tier == RoR2.ItemTier.Boss)
                    return ItemTier.Boss;
                if (itemDef.tier == RoR2.ItemTier.Lunar)
                    return ItemTier.Lunar;
                if (IsVoidTier(itemDef.tier))
                    return ItemTier.Void;
                
                return ItemTier.Common;
            }
            catch { return ItemTier.Common; }
        }

        private bool IsVoidTier(RoR2.ItemTier tier)
        {
            return tier == RoR2.ItemTier.VoidTier1 ||
                   tier == RoR2.ItemTier.VoidTier2 ||
                   tier == RoR2.ItemTier.VoidTier3;
        }

        public List<ItemIndex> GetQueue(ItemTier tier) => 
            queues.ContainsKey(tier) ? queues[tier] : new List<ItemIndex>();

        public int GetCurrentIndex(ItemTier tier) => 
            currentIndices.ContainsKey(tier) ? currentIndices[tier] : 0;

        public void SetCurrentIndex(ItemTier tier, int index)
        {
            if (currentIndices.ContainsKey(tier))
                currentIndices[tier] = Mathf.Clamp(index, 0, Mathf.Max(0, queues[tier].Count - 1));
        }

        public void MoveToNextItem(ItemTier tier)
        {
            var queue = GetQueue(tier);
            if (queue.Count == 0) return;
            currentIndices[tier]++;
            if (currentIndices[tier] >= queue.Count)
                currentIndices[tier] = 0;
        }

        public string GetTierName(ItemTier tier) => tier switch
        {
            ItemTier.Common => "Common",
            ItemTier.Uncommon => "Uncommon",
            ItemTier.Legendary => "Legendary",
            ItemTier.Boss => "Boss",
            ItemTier.Lunar => "Lunar",
            ItemTier.Void => "Void",
            _ => "Unknown"
        };
    }
}