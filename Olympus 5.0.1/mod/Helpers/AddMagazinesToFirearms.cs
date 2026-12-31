using SPTarkov.Common.Logger;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;
using System.Text.Json;
using TemplateItem = SPTarkov.Server.Core.Models.Eft.Common.Tables.TemplateItem;

namespace MountOlympus.Helpers
{
    // Runs at PostLoad rather than being called from Olympus's Preload stage.
    // This edits an existing firearm's magazine-slot filter - it doesn't
    // create new database entries, so it doesn't need Preload's guarantees.
    // Running at PostLoad instead means it's safe to reference firearms added
    // by OTHER mods (e.g. custom weapons), since PostLoad is guaranteed to
    // run after every mod's own database setup is finished, regardless of
    // what priority that other mod happens to use internally.
    [Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
    public class AddMagazinesToFirearms(SptLogger<AddMagazinesToFirearms> logger, TemplateTable templateTable, ModHelper modHelper)
        : IOnLoad
    {
        public Task OnLoadAsync(CancellationToken cancellationToken)
        {
            Apply();
            return Task.CompletedTask;
        }

        public void Apply()
        {
            try
            {
                var modPath = modHelper.GetAbsolutePathToModFolder(System.Reflection.Assembly.GetExecutingAssembly());
                var mapPath = System.IO.Path.Combine(modPath, "Modifiers", "firearmMags.json");

                if (!System.IO.File.Exists(mapPath))
                {
                    logger.Warning("[Olympus][AddMagazinesToFirearms] firearmMags.json not found.");
                    return;
                }

                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(mapPath));
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return;

                var items = templateTable.Items;
                if (items == null)
                {
                    logger.Warning("[Olympus][AddMagazinesToFirearms] Unable to locate templates.items.");
                    return;
                }

                const string magSlotName = "mod_magazine";

                foreach (var firearmProp in doc.RootElement.EnumerateObject())
                {
                    var firearmId = firearmProp.Name;

                    if (!firearmProp.Value.TryGetProperty("maglist", out var maglistEl) || maglistEl.ValueKind != JsonValueKind.Array)
                        continue;

                    var mags = maglistEl.EnumerateArray().Select(e => e.GetString()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                    if (mags.Count == 0)
                        continue;

                    // Weapon may belong to a mod that isn't installed (e.g. WTT Armory) - skip quietly.
                    if (!items.TryGetValue(firearmId, out var firearmTpl) || firearmTpl?.Properties?.Slots == null)
                        continue;
                    dynamic firearmObj = firearmTpl;

                    foreach (dynamic slot in firearmObj.Properties.Slots)
                    {
                        if (slot.Name == magSlotName)
                        {
                            dynamic filterCollection = slot.Properties.Filters[0].Filter;
                            int addedCount = 0;

                            foreach (var mag in mags)
                            {
                                if (!filterCollection.Contains(mag))
                                {
                                    filterCollection.Add(mag);
                                    addedCount++;
                                }
                            }

                            logger.Info($"[Olympus][AddMagazinesToFirearms] Added {addedCount} magazines to firearm '{firearmId}'.");
                            break;
                        }
                    }
                }

                // Debug helper: list every firearm that takes a magazine but has no Olympus mag assigned.
                var cfg = modHelper.GetJsonDataFromFile<MountOlympus.Olympus.ModConfig>(modPath, "MOConfig.jsonc");
                if (cfg?.EnableDebugLogging == true)
                    ReportUncoveredFirearms(items, doc.RootElement, magSlotName);
            }
            catch (Exception ex)
            {
                logger.Error($"[Olympus][AddMagazinesToFirearms] Error: {ex.Message}");
            }
        }
            private void ReportUncoveredFirearms(Dictionary<MongoId, TemplateItem> items, JsonElement root, string magSlotName)
        {
            const string weaponBase = "5422acb9af1c889c16000029";
            var covered = new HashSet<string>(root.EnumerateObject().Select(p => p.Name));
            var missing = new List<string>();

            foreach (var (id, item) in items)
            {
                if (item.Properties?.Slots == null || !item.Properties.Slots.Any(sl => sl.Name == magSlotName))
                    continue;

                // Walk up the parent chain to confirm it's a weapon
                var cur = item.Parent;
                var isWeapon = false;
                for (var depth = 0; depth < 12 && items.TryGetValue(cur, out var par); depth++)
                {
                    if (par.Id.ToString() == weaponBase) { isWeapon = true; break; }
                    cur = par.Parent;
                }
                if (!isWeapon && cur.ToString() != weaponBase) continue;

                if (!covered.Contains(id.ToString()))
                    missing.Add($"{id} ({item.Name})");
            }

            logger.Info($"[Olympus][AddMagazinesToFirearms] Firearms with a magazine slot and no Olympus mags: {missing.Count}");
            foreach (var m in missing.OrderBy(x => x))
                logger.Info($"[Olympus][AddMagazinesToFirearms]   uncovered: {m}");
        }
    }
}