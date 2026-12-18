using MessagePack;

namespace MementoMori.Ortega.Share.Data.ApiInterface.Tutorial;

[MessagePackObject(true)]
[OrtegaApi("tutorial/openContent", true, false)]
public class OpenContentRequest : ApiRequestBase
{
    public List<long> OpenContentIdList { get; set; }
}
