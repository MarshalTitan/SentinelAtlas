namespace SentinelAtlas;

internal static class Demo
{
    public static Feature Create(Settings options)
    {
        var time = new DateTimeOffset(2026,12,19,15,0,0,TimeSpan.Zero);
        var f = new Feature(options,()=>{}) { Clock=()=>time };
        f.SelectCharacter(1);
        var world=new World();
        var zone=new Zone(148,"Central Shroud","The Black Shroud","A Realm Reborn",4,0);
        var area=new Area(4,100,0,0,"","Central Shroud");
        var other=new Zone(152,"East Shroud","The Black Shroud","A Realm Reborn",5,0);
        world.Maps[4]=area;world.Zones[148]=zone;zone.Maps.Add(4);world.Zones[152]=other;
        world.Zones[397]=new(397,"Coerthas Western Highlands","Coerthas","Heavensward",0,1);
        var j=f.Book!;
        void Add(Entry kind,uint id,string name,float x,float y,State reading,bool pin=false)
        {
            var row=new Objective(148,kind,id,name,"Explore this location and check the corresponding game log.",area.FromCoords(x,y));
            world.Add(row);world.Observe(row,reading,j,time);
            if(pin)j.Pins.Add(row.Key);
        }
        Add(Entry.Aetheryte,1,"Bentbranch Meadows",21.7f,22.5f,State.Complete);
        Add(Entry.Adventure,2,"The Guardian Tree",15.5f,14.0f,State.Missing,true);
        Add(Entry.Gather,3,"Maple Log",23,16,State.Complete);
        Add(Entry.Gather,4,"Elm Log",19,18,State.Missing,true);
        Add(Entry.Gather,5,"Earth Shard",29,21,State.Complete);
        Add(Entry.Quest,6,"A Hearer's Challenge",23,22,State.Complete);
        Add(Entry.Quest,7,"The forest path",26,23,State.Missing);
        Add(Entry.Fish,8,"Crayfish",17,19,State.Complete);
        Add(Entry.BigFish,9,"The Matriarch",27,28,State.Missing,true);
        Add(Entry.Achievement,10,"Local exploration",30,20,State.Unverified);
        Add(Entry.Hunt,11,"Laideronnette",11,16,State.Reference);
        Add(Entry.Triad,12,"Card player",22,23,State.Missing);
        Add(Entry.Vendor,13,"Merchant",15,21,State.Reference);
        f.Install(world); f.Travel(148);
        return f;
    }
}
