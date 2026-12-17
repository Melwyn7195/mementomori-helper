using MementoMori.Ortega.Share.Data.DtoInfo;
using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;

[MessagePackObject(true)]
public class SkipTutorialResponse : ApiResponseBase, IUserSyncApiResponse
{
    public UserBattleAutoDtoInfo UserBattleAutoDtoInfo { get; set; }

    public UserSyncData UserSyncData { get; set; }
}
