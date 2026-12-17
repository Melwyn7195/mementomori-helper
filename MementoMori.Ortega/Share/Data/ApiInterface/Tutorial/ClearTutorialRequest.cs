using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;

[MessagePackObject(true)]
[OrtegaApi("tutorial/clearTutorial", true, false)]
public class ClearTutorialRequest : ApiRequestBase
{
    public long ClearTutorialId { get; set; }
}
