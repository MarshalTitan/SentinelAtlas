using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Numerics;

namespace SentinelAtlas;

// This worker reads immutable sheet data only. Native unlocks, inventory, IPC, coordinates of
// the local player and texture handles stay on the framework thread. Publish once, never per row.
internal sealed class Index(IDataManager data, CancellationToken token)
{
    private readonly World world = new();
    private readonly Dictionary<(uint,uint),Spot> exits = [];
    private readonly Dictionary<uint,List<(uint Territory, Spot? At)>> shops = [];
    private readonly Dictionary<uint,Spot> currents = [];
    private readonly Dictionary<uint,uint> zoneByName = [];
    private readonly Dictionary<uint,uint> zoneByMap = [];
    private readonly Dictionary<uint,uint> zoneByDuty = [];
    private readonly Dictionary<uint,(uint Zone,string Name,Spot? At)> fates = [];
    private readonly Dictionary<uint,(uint Zone,Spot? At)> questPlaces=[];
    private int budget;
    private void Check()
    {
        if (++budget % 256 == 0) token.ThrowIfCancellationRequested();
    }
    private void Read(string name, System.Action action)
    {
        token.ThrowIfCancellationRequested();
        try { action(); }
        catch (OperationCanceledException) { throw; }
        catch { world.Unavailable.Add(name); }
    }
    public World Build()
    {
        Geography();
        Read("Landmarks", Landmarks);
        Read("Flight", Flight);
        Read("Sightseeing", Sights);
        Read("Quests", Quests);
        Read("FATEs", Events);
        Read("Achievements", Achievements);
        Read("Fishing", Fishing);
        Read("Gathering", Gathering);
        Read("Hunts", Hunts);
        Read("Blue magic", Spells);
        Read("Vendor rewards", Vendors);
        return world;
    }

    private void Geography()
    {
        foreach(var t in data.GetExcelSheet<TerritoryType>())
        {
            Check();
            string? name=t.PlaceName.ValueNullable?.Name.ExtractText();
            if (t.RowId==0 || string.IsNullOrWhiteSpace(name)) continue;
            string? region=t.PlaceNameRegion.ValueNullable?.Name.ExtractText();
            var exp=t.ExVersion.ValueNullable?.Name.ExtractText();
            world.Zones[t.RowId]=new(t.RowId,name,string.IsNullOrWhiteSpace(region)?"Other regions":region,
                string.IsNullOrWhiteSpace(exp)?$"Expansion {t.ExVersion.RowId}":exp,t.Map.RowId,t.ExVersion.RowId);
            if(t.ContentFinderCondition.RowId!=0) zoneByDuty.TryAdd(t.ContentFinderCondition.RowId,t.RowId);
            if(t.Map.RowId!=0 && t.ContentFinderCondition.RowId==0) zoneByName.TryAdd(t.PlaceName.RowId,t.RowId);
        }
        foreach(var m in data.GetExcelSheet<Map>())
        {
            Check();
            if (m.RowId==0 || m.SizeFactor==0) continue;
            var id=m.Id.ExtractText();
            string? sub=m.PlaceNameSub.ValueNullable?.Name.ExtractText();
            string path=id.Length==0?"":$"ui/map/{id}/{id.Replace("/","")}_m.tex";
            var area=new Area(m.RowId,m.SizeFactor,m.OffsetX,m.OffsetY,path,string.IsNullOrWhiteSpace(sub)?$"Map {m.RowId}":sub);
            world.Maps[m.RowId]=area;
            var tid=m.TerritoryType.RowId;
            zoneByMap[m.RowId]=tid;
            if (world.Zones.TryGetValue(tid,out var zone)) zone.Maps.Add(m.RowId);
        }
        foreach(var z in world.Zones.Values)
            if (world.Maps.ContainsKey(z.Map) && !z.Maps.Contains(z.Map)) z.Maps.Insert(0,z.Map);
    }

    private Spot? Pin(Level l)
    {
        if (!world.Zones.TryGetValue(l.Territory.RowId,out var zone)) return null;
        var map=l.Map.RowId==0?zone.Map:l.Map.RowId;
        return zone.Maps.Contains(map) && world.Maps.TryGetValue(map,out var area) ? area.FromWorld(l.X,l.Z) is {} position ? position with { Elevation=l.Y } : null : null;
    }

    private void Landmarks()
    {
        var npcs=data.GetExcelSheet<ENpcBase>();
        var people=data.GetExcelSheet<ENpcResident>();
        var objects=data.GetExcelSheet<EObj>();
        var checkedNpc=new HashSet<(uint,uint)>();
        foreach(var l in data.GetExcelSheet<Level>())
        {
            Check();
            uint id=l.Object.RowId, tid=l.Territory.RowId;
            if (id==0 || !world.Zones.ContainsKey(tid)) continue;
            switch (l.Type)
            {
                case 12 or 14:
                    if (Pin(l) is {} pt) exits.TryAdd((tid,id),pt);
                    break;
                case 45:
                    if (objects.GetRowOrDefault(id) is {} obj && obj.Data.RowId>=0x2B0000 && obj.Data.RowId<0x2C0000 && Pin(l) is {} pin)
                        currents.TryAdd(obj.Data.RowId,pin);
                    break;
                case 8:
                    if (!checkedNpc.Add((id,tid)) || npcs.GetRowOrDefault(id) is not {} npc || people.GetRowOrDefault(id) is not {} person) continue;
                    string name=person.Singular.ExtractText();
                    foreach(var link in npc.ENpcData)
                    {
                        if(link.RowId==0) continue;
                        if(link.Is<TripleTriad>() && data.GetExcelSheet<TripleTriadResident>().GetRowOrDefault(link.RowId) is {Order:<ushort.MaxValue})
                        {
                            var cards=data.GetExcelSheet<TripleTriad>().GetRowOrDefault(link.RowId);
                            var rewards=new List<string>();
                            if (cards is {} game) foreach(var r in game.ItemPossibleReward)
                                if(r.RowId!=0 && r.ValueNullable is {} item) rewards.Add(item.Name.ExtractText());
                            world.Add(new(tid,Entry.Triad,link.RowId,name,"Win a Triple Triad match."+
                                (rewards.Count==0?"":" Possible rewards · "+string.Join(", ",rewards)),Pin(l)));
                        }
                        else if(link.Is<SpecialShop>() || link.Is<GilShop>() || link.Is<CollectablesShop>() ||
                            link.Is<InclusionShop>() || link.Is<GCShop>())
                        {
                            world.Add(new(tid,Entry.Vendor,id,name,"Speak to this vendor. Shop access depends on story and unlocks.",Pin(l)));
                            if (!shops.TryGetValue(link.RowId,out var locations)) shops[link.RowId]=locations=[];
                            locations.Add((tid,Pin(l)));
                        }
                    }
                    break;
            }
        }
    }

    private void Flight()
    {
        // Some Aetheryte.Level links identify placements with no Level sheet row.
        var byRange = new Dictionary<uint,Area>();
        foreach(var map in data.GetExcelSheet<Map>())
            if (map.MapMarkerRange!=0 && world.Maps.TryGetValue(map.RowId,out var area)) byRange.TryAdd(map.MapMarkerRange,area);
        foreach(var mark in data.GetSubrowExcelSheet<MapMarker>().Flatten())
            if(mark.DataType==3 && byRange.TryGetValue(mark.RowId,out var m) && m.FromPixel(mark.X,mark.Y) is {} at)
                exits.TryAdd((zoneByMap[m.Id],mark.DataKey.RowId),at);
        foreach(var a in data.GetExcelSheet<Aetheryte>())
        {
            Check();
            if (a.RowId==0 || !a.IsAetheryte || a.Invisible) continue;
            var tid=a.Territory.RowId;
            var pin=exits.GetValueOrDefault((tid,a.RowId));
            if (pin==null)
                foreach(var loc in a.Level)
                    if (loc.ValueNullable is {} l && l.Territory.RowId==tid && (pin=Pin(l))!=null) break;
            world.Add(new(tid,Entry.Aetheryte,a.RowId,a.PlaceName.ValueNullable?.Name.ExtractText()??a.Singular.ExtractText(),"Attune to the aetheryte to enable teleportation.",pin));
        }
        foreach(var group in data.GetExcelSheet<AetherCurrentCompFlgSet>())
        {
            int i=0;
            foreach(var cur in group.AetherCurrents)
            {
                if (cur.RowId==0 || cur.ValueNullable is not {} row) continue;
                i++; var at=currents.GetValueOrDefault(cur.RowId);
                var text="Use your Aether Compass in this area, then attune to the current.";
                var name=$"Aether current {i}";
                if(row.Quest.RowId>0 && row.Quest.ValueNullable is {} quest)
                {
                    text="Complete the quest to attune."; name=quest.Name.ExtractText();
                    if(quest.IssuerLocation.ValueNullable is {} l && group.Territory.RowId==l.Territory.RowId) at=Pin(l);
                }
                world.Add(new(group.Territory.RowId,Entry.Current,cur.RowId,name,text,at));
            }
        }
    }
    private void Sights()
    {
        foreach(var a in data.GetExcelSheet<Adventure>())
        {
            Check();
            if (a.RowId<0x210000 || a.IconList==0 || a.Level.ValueNullable is not {} l) continue;
            var name=a.Name.ExtractText();
            var emote=a.Emote.ValueNullable?.Name.ExtractText();
            world.Add(new(l.Territory.RowId,Entry.Adventure,a.RowId,name.Length==0?$"Vista {a.RowId-0x210000+1}":name,
                $"{emote}  ·  {a.Impression.ExtractText()}",Pin(l)));
        }
    }
    private void Quests()
    {
        foreach(var q in data.GetExcelSheet<Quest>())
        {
            Check();
            if (q.RowId==0 || q.IsRepeatable || q.Festival.RowId!=0 || q.IssuerLocation.RowId==0 ||
                q.IssuerLocation.ValueNullable is not {} l || !world.Zones.ContainsKey(l.Territory.RowId)) continue;
            string name=q.Name.ExtractText();
            if(name.Length==0) continue;
            var zone=l.Territory.RowId;
            var at=Pin(l);
            questPlaces[q.RowId]=(zone,at);
            bool unlock=q.InstanceContentUnlock.RowId!=0 || q.SystemReward[0]!=0 || q.EmoteReward.RowId!=0 || q.ClassJobUnlock.RowId!=0 || q.ActionReward.RowId!=0;
            var requirements=new List<string>();
            foreach(var r in q.PreviousQuest) if (r.RowId>0 && r.ValueNullable is {} pre) requirements.Add(pre.Name.ExtractText());
            var text=$"Level {q.ClassJobLevel[0]} · {q.ClassJobCategory0.ValueNullable?.Name.ExtractText()}";
            if (requirements.Count>0) text+=" · Prior quests: "+string.Join(", ",requirements);
            if (q.InstanceContentUnlock.RowId!=0) text+=" · Unlocks a duty";
            if (q.GilReward>0) text+=$" · {q.GilReward:N0} gil";
            if (q.ItemRewardType is 1 or 3 or 5)
                foreach(var offer in q.Reward)
                    if (offer.RowId>0) Reward(zone,offer.RowId,"Quest · "+name,at);
            foreach(var option in q.OptionalItemReward)
                if (option.RowId>0) Reward(zone,option.RowId,"Quest choice · "+name,at);
            world.Add(new(zone,unlock?Entry.Unlock:Entry.Quest,q.RowId,name,text,at));
        }
    }
    private void Events()
    {
        foreach(var group in data.GetExcelSheet<FateProgressUI>())
        {
            if (!world.Zones.TryGetValue(group.Location.RowId,out var z) || group.ReqFatesToRank2==0) continue;
            int max=z.MaxRank=group.ReqFatesToRank4==0?3:4;
            world.Add(new(z.Id,Entry.Rank,z.Id,"Shared FATE progress",$"Check Travel → Shared FATE and record your rank. Required per rank · {group.ReqFatesToRank2}, {group.ReqFatesToRank3}"+(max==4?$", {group.ReqFatesToRank4}":"")));
        }
        var levels=data.GetExcelSheet<Level>();
        foreach(var f in data.GetExcelSheet<Fate>())
        {
            Check();
            if (f.RowId==0 || f.Location==0 || levels.GetRowOrDefault(f.Location) is not {} l) continue;
            var name=f.Name.ExtractText();
            if(name.Length==0) continue;
            fates[f.RowId]=(l.Territory.RowId,name,Pin(l));
            world.Add(new(l.Territory.RowId,Entry.Fate,f.RowId,name,$"Lv. {f.ClassJobLevel} · {f.Objective.ExtractText()} · Availability varies.",Pin(l)));
        }
    }
    private void Achievements()
    {
        var sets=data.GetExcelSheet<AetherCurrentCompFlgSet>();
        foreach(var a in data.GetExcelSheet<Achievement>())
        {
            Check();
            if (a.RowId==0 || a.AchievementCategory.RowId==0) continue;
            var name=a.Name.ExtractText();
            var desc=a.Description.ExtractText();
            void Add(uint zone,Spot? at)
            {
                world.Add(new(zone,Entry.Achievement,a.RowId,name,desc,at));
                if(a.Item.RowId!=0) Reward(zone,a.Item.RowId,"Achievement · "+name,at);
            }
            if(a.Type==8) Add(zoneByMap.GetValueOrDefault(a.Key.RowId),null);
            if(a.Type==20 && sets.GetRowOrDefault(a.Key.RowId) is {} set) Add(set.Territory.RowId,null);
            if(a.Type is 6 or 9 or 24 && questPlaces.TryGetValue(a.Key.RowId,out var q)) Add(q.Zone,q.At);
            if(desc.Contains("FATE",StringComparison.OrdinalIgnoreCase))
                foreach(var fate in fates.Values)
                    if(fate.Name.Length>=6 && desc.Contains(fate.Name,StringComparison.OrdinalIgnoreCase)) Add(fate.Zone,fate.At);
        }
    }
    private void Fishing()
    {
        var fish=new Dictionary<uint,(uint Param,bool Big)>();
        foreach(var f in data.GetExcelSheet<FishParameter>())
            if(f.IsInLog && f.Item.RowId>0) fish[f.Item.RowId]=(f.RowId,f.AchievementCredit>0);
        foreach(var s in data.GetExcelSheet<FishingSpot>())
        {
            Check();
            if (!world.Zones.TryGetValue(s.TerritoryType.RowId,out var zone)) continue;
            var spot=world.Maps.GetValueOrDefault(zone.Map)?.FromPixel(s.X,s.Z);
            var place=s.PlaceName.ValueNullable?.Name.ExtractText()??"Fishing hole";
            world.Add(new(zone.Id,Entry.FishingHole,s.RowId,place,$"Level {s.GatheringLevel} · Fish the surrounding waters.",spot));
            foreach(var item in s.Item)
                if(item.RowId>0 && fish.TryGetValue(item.RowId,out var f) && item.ValueNullable is {} row)
                    world.Add(new(zone.Id,f.Big?Entry.BigFish:Entry.Fish,f.Param,row.Name.ExtractText(),
                        $"{place} · Lv. {s.GatheringLevel} · Check bait, time and weather in the Fishing Log.",spot,row.RowId));
        }
    }
    private void Gathering()
    {
        var items=data.GetExcelSheet<Item>();
        var entries=data.GetExcelSheet<GatheringItem>();
        foreach(var p in data.GetExcelSheet<GatheringPoint>())
        {
            Check();
            if (!world.Zones.ContainsKey(p.TerritoryType.RowId) || p.GatheringPointBase.ValueNullable is not {} b || b.GatheringType.RowId>3) continue;
            var tid=p.TerritoryType.RowId;
            var pin=exits.GetValueOrDefault((tid,p.RowId));
            foreach(var i in b.Item)
            {
                if (i.RowId==0 || i.RowId>ushort.MaxValue || entries.GetRowOrDefault(i.RowId) is not {} entry || entry.Item.RowId==0 ||
                    items.GetRowOrDefault(entry.Item.RowId) is not {} item) continue;
                world.Add(new(tid,Entry.Gather,i.RowId,item.Name.ExtractText(),
                    $"{b.GatheringType.ValueNullable?.Name.ExtractText()} · Lv. {b.GatheringLevel} · {p.PlaceName.ValueNullable?.Name.ExtractText()} · Log credit applies to the material.",pin,item.RowId){Job=b.GatheringType.RowId<2?16u:17u});
            }
        }
    }
    private void Hunts()
    {
        foreach(var t in data.GetExcelSheet<TerritoryType>())
            if (t.NotoriousMonsterTerritory.RowId>0 && t.NotoriousMonsterTerritory.ValueNullable is {} list)
                foreach(var monster in list.NotoriousMonsters)
                    if(monster.RowId>0 && monster.ValueNullable is {} row && row.BNpcName.ValueNullable is {} monsterName)
                        world.Add(new(t.RowId,Entry.Hunt,row.BNpcName.RowId,monsterName.Singular.ExtractText(),
                            "Elite mark · Check a live hunt report for the spawn location."));
        foreach(var mob in data.GetExcelSheet<MobHuntTarget>())
            if(mob.Map.RowId>0 && zoneByMap.TryGetValue(mob.Map.RowId,out var zone) && mob.Name.ValueNullable is {} monsterName)
                world.Add(new(zone,Entry.Hunt,mob.Name.RowId,monsterName.Singular.ExtractText(),
                    "Hunt target · "+mob.PlaceName.ValueNullable?.Name.ExtractText(),fates.GetValueOrDefault(mob.FATE.RowId).At));
    }
    private void Spells()
    {
        var spells=data.GetExcelSheet<AozAction>();
        foreach(var r in data.GetExcelSheet<AozActionTransient>())
        {
            var zone=r.LocationKey switch { 1=>zoneByName.GetValueOrDefault(r.Location.RowId),4=>zoneByDuty.GetValueOrDefault(r.Location.RowId),_=>0u };
            if(zone==0 || spells.GetRowOrDefault(r.RowId) is not {} spell || spell.Action.ValueNullable is not {} action || action.UnlockLink.RowId==0) continue;
            world.Add(new(zone,Entry.Spell,r.RowId,action.Name.ExtractText(),$"Blue Mage spell {r.Number} · Witness the attack before the enemy dies."));
        }
    }
    private void Vendors()
    {
        foreach(var shop in data.GetExcelSheet<SpecialShop>())
        {
            Check();
            if(!shops.TryGetValue(shop.RowId,out var locations)) continue;
            foreach(var offer in shop.Item)
                foreach(var receive in offer.ReceiveItems)
                    if(receive.ReceiveCount>0 && receive.Item.RowId>0)
                        foreach(var location in locations)
                            Reward(location.Territory,receive.Item.RowId,shop.Name.ExtractText()+" · Confirm the cost with this vendor.",location.At);
        }
        foreach(var shop in data.GetSubrowExcelSheet<GilShopItem>().Flatten())
        {
            Check();
            if(shops.TryGetValue(shop.RowId,out var locations) && shop.Item.ValueNullable is {} item)
                foreach(var location in locations) Reward(location.Territory,item.RowId,$"Vendor · {item.PriceMid:N0} gil",location.At);
        }
    }
    private void Reward(uint zone,uint itemId,string source,Spot? pin)
    {
        if (data.GetExcelSheet<Item>().GetRowOrDefault(itemId) is not {} item) return;
        var name=item.Name.ExtractText();
        if (item.ItemAction.RowId!=0 && item.ItemAction.ValueNullable is {} action && action.Data[0]>0)
        {
            uint unlock=action.Data[0];
            if(action.Action.RowId==1322) world.Add(new(zone,Entry.Mount,unlock,name,source,pin,itemId));
            if(action.Action.RowId==853) world.Add(new(zone,Entry.Minion,unlock,name,source,pin,itemId));
        }
        if (item.AdditionalData.RowId!=0 && item.AdditionalData.Is<Orchestrion>())
            world.Add(new(zone,Entry.Music,item.AdditionalData.RowId,name,source,pin,itemId));
        if(item.EquipSlotCategory.RowId>0 && item.ModelMain>0)
            world.Add(new(zone,Entry.Gear,itemId,name,source,pin,itemId));
    }
}
