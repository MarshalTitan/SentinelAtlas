using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace SentinelAtlas;

internal sealed partial class Feature
{
    private readonly IFateTable? fates;
    private unsafe void ReadFates()
    {
        // Only sample the displayed tab after the user opens Shared FATE. Never request packets.
        try
        {
            var agent=AgentFateProgress.Instance();
            if(agent!=null && agent->IsAgentActive() && agent->TabIndex<agent->Tabs.Length)
            {
                var tab=agent->Tabs[agent->TabIndex];
                foreach(ref readonly var data in tab.Zones)
                {
                    if(!atlas.Zones.TryGetValue(data.TerritoryTypeId,out var zone) || zone.MaxRank!=data.MaxRank)continue;
                    var observed=new SharedFate(data.CurrentRank,data.MaxRank,data.FateProgress,data.NeededFates);
                    if(observed.Valid)zone.Shared=observed;
                }
            }
        }
        catch { /* A system window may have just closed. */ }

        // Some FATE locations use level design IDs that do not correspond to Level rows.
        // Keep observed positions as references, never as proof the character completed a FATE.
        if(fates==null || !atlas.Maps.TryGetValue(currentMap,out var map) || !atlas.Zones.ContainsKey(current))return;
        try
        {
            for(int i=0;i<Math.Min(64,fates.Length);i++)
            {
                var fate=fates[i];
                if(fate==null || !fates.IsValid(fate) || fate.FateId==0 || fate.TerritoryType.RowId!=current)continue;
                var id=fate.FateId;
                if(atlas.ByKey.ContainsKey($"{current}/{(int)Entry.Fate}/{id}"))continue;
                var point=fate.Position;
                if(map.FromWorld(point.X,point.Z) is not {} spot) continue;
                atlas.AddReference(new(current,Entry.Fate,id,fate.Name.TextValue,
                    $"Level {fate.Level} · Observed spawn. Check the game map for current availability.",spot with {Elevation=point.Y}));
            }
        }
        catch { /* Keep the last known positions if the active list changed. */ }
    }
}
