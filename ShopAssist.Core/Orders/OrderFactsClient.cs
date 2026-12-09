using Microsoft.Extensions.AI;
using System.Text.Json;

namespace ShopAssist.Core.Orders;

public sealed record OrderSnapshot(bool Found,string OrderNumber,string? CustomerId,string? Status,decimal? Total,string? DeliveredOn);
public sealed class OrderFactsClient(AIFunction factsTool)
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    public async Task<OrderSnapshot?> GetAsync(string orderNumber, CancellationToken ct = default)
    {
        var raw = await factsTool.InvokeAsync(
            new AIFunctionArguments(new Dictionary<string, object?> { ["orderNumber"] = orderNumber }), ct);

        // MCP results can arrive wrapped, for example {"Text": "..."}. Unwrap to the JSON string.
        var element = JsonSerializer.SerializeToElement(raw);

        var json = element.ValueKind == JsonValueKind.String ? element.GetString()!
                 : element.TryGetProperty("Text", out var text) ? text.GetString()!
                 : element.GetRawText();

        return JsonSerializer.Deserialize<OrderSnapshot>(json, Options);
    }

}
