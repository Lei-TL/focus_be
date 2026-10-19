namespace WebApis.Endpoints.SessionModule.Detail;

// Q4: id bind từ route; UUID sai cú pháp do binder trả 400, không cần rule riêng.
public sealed class DetailSessionRequest
{
    public Guid Id { get; set; }
}
