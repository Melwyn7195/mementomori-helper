using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;

[MessagePackObject(true)]
public class OpenContentResponse : ApiResponseBase, IUserSyncApiResponse
{
    public UserSyncData UserSyncData { get; set; }
}
