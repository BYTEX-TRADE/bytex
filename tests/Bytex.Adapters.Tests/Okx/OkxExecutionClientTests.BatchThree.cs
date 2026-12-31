using System.Text.Json;
using Bytex.Adapters.Okx;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Common;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;

namespace Bytex.Adapters.Tests.Okx;

public sealed partial class OkxExecutionClientTests
{
    [Fact]
    public async Task Issue3405_BatchThree_PrivateRestAndSocketLoginShareMeasuredVenueTime()
    {
        await using Rig rig = new();
        static DateTimeOffset ServerNow() => DateTimeOffset.UtcNow.AddMinutes(6);
        rig.Routes.On("GET", "/api/v5/public/time", _ => StubResponse.Json(OkxPayloads.Envelope(
            JsonSerializer.Serialize(new[] { new { ts = ServerNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) } }))));
        var earliest = ServerNow().AddSeconds(-2);
        await rig.ConnectAsync();
        using var login = JsonDocument.Parse(await rig.Session.ReceiveTextAsync());
        var latest = ServerNow().AddSeconds(2);
        string signed = Assert.Single(rig.Server.RequestsTo(BalancePath)).Header(OkxVenue.HeaderTimestamp)!;
        long seconds = long.Parse(login.RootElement.GetProperty("args")[0].GetProperty("timestamp").GetString()!,
            System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(DateTimeOffset.Parse(signed, System.Globalization.CultureInfo.InvariantCulture), earliest, latest);
        Assert.InRange(seconds, earliest.ToUnixTimeSeconds(), latest.ToUnixTimeSeconds());
    }
}
