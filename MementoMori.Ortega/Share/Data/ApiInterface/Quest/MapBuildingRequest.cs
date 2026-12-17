using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Quest;

[MessagePackObject(true)]
[OrtegaApi("quest/mapBuilding", true, false)]
public class MapBuildingRequest : ApiRequestBase
{
    public long QuestMapBuildingId { get; set; }

    public int SelectedIndex { get; set; }
}
