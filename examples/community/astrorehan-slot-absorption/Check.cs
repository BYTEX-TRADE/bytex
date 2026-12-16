#:project SlotAbsorption.csproj
#:property PublishAot=false

using Astrorehan.SlotAbsorption;

var time = new DateTimeOffset(2025, 1, 16, 0, 0, 0, TimeSpan.Zero);
var up = Warm(150m);
if (up.Update(time.AddHours(4), 103m, 99m, 102m, 10m) != null
    || up.Update(time.AddHours(8), 104m, 101m, 103m, 10m) != (1, 98m, time.AddHours(32)))
{
    throw new InvalidOperationException("A wick is insufficient. A second-bar close outside should enter.");
}

var down = Warm(150m);
if (down.Update(time.AddHours(4), 100m, 96m, 97m, 10m) != (-1, 102m, time.AddHours(28)))
{
    throw new InvalidOperationException("Expected a short with the high as stop.");
}

var expired = Warm(150m);
var quiet = Warm(149m);
if (expired.Update(time.AddHours(4), 101m, 99m, 100m, 10m) != null
    || expired.Update(time.AddHours(8), 101m, 99m, 100m, 10m) != null
    || expired.Update(time.AddHours(12), 104m, 99m, 103m, 10m) != null
    || quiet.Update(time.AddHours(4), 104m, 99m, 103m, 10m) != null)
{
    throw new InvalidOperationException("Expired or sub-threshold setup entered.");
}

Signal Warm(decimal volume)
{
    var signal = new Signal();
    for (int i = 90; i > 0; i--)
    {
        // Midnight's median is 100 even though all five other slots trade ten times as much.
        signal.Update(time.AddHours(-4 * i), 103m, 97m, 100m, i % 6 == 0 ? 100m : 1000m);
    }
    if (signal.Update(time, 102m, 98m, 100m, volume) != null)
    {
        throw new InvalidOperationException("Entered on the setup bar.");
    }
    return signal;
}
