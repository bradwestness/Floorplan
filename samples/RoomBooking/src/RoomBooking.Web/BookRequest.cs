using System.Text.Json.Serialization;

namespace RoomBooking.Web;

public sealed record BookRequest(Guid Id, [property: JsonRequired] int Start, int? End);
