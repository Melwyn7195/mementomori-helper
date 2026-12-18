using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;

[MessagePackObject(true)]
[OrtegaApi("tutorial/skipTutorial", true, false)]
public class SkipTutorialRequest : ApiRequestBase
{
    public List<long> SkipTutorialIdList { get; set; }
}
