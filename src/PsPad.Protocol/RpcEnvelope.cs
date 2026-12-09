using System.Runtime.Serialization;

namespace PsPad.Protocol
{
    [DataContract]
    public sealed class RpcEnvelope
    {
        [DataMember(Name = "kind", Order = 1)]
        public string Kind { get; set; } = string.Empty; // "request", "response", "event"

        [DataMember(Name = "id", Order = 2, EmitDefaultValue = false)]
        public string? Id { get; set; }

        [DataMember(Name = "method", Order = 3)]
        public string Method { get; set; } = string.Empty;

        [DataMember(Name = "payloadJson", Order = 4, EmitDefaultValue = false)]
        public string? PayloadJson { get; set; }

        [DataMember(Name = "error", Order = 5, EmitDefaultValue = false)]
        public string? Error { get; set; }
    }
}
