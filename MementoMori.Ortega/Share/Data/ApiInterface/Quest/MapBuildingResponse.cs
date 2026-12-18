using MementoMori.Ortega.Share.Data.Item;
using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Quest;

[MessagePackObject(true)]
public class MapBuildingResponse : ApiResponseBase, IUserSyncApiResponse
{
    public List<UserItem> RewardItems { get; set; }

    public UserSyncData UserSyncData { get; set; }
}
