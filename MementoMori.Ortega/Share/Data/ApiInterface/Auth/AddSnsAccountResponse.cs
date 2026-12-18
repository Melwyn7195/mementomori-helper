using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Auth;

[MessagePackObject(true)]
public class AddSnsAccountResponse : ApiResponseBase, IUserSyncApiResponse
{
    public UserSyncData UserSyncData { get; set; }
}
