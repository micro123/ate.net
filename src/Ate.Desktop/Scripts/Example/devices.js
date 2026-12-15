function load(command, amps, station, route, dut) {
    if (command !== "set" || route.Channel !== "I1")
        throw new Error("Load routing error");
    if (!dut.seated) throw new Error("Fixture not seated at " + station);
    dut.current = amps;
    return amps;
}

function contact(command, arg, station, route, dut) {
    if (command !== "check" || route.Channel !== "READY")
        throw new Error("Fixture routing error");
    return dut.seated ? 1 : 0;
}

function measure(command, arg, station, route, dut) {
    if (route.Channel === "IN") return dut.nominal;
    if (route.Channel !== "OUT") throw new Error("No signal at " + route.Channel);
    const resistance = dut.resistance + (dut.fault ? 0.15 : 0);
    return dut.nominal - resistance * dut.current;
}

function sample(command, count, station, route, dut) {
    if (!Number.isInteger(count) || count < 16 || count > 512)
        throw new Error("Invalid sample count");
    const dc = measure("read", 0, station, route, dut);
    const peak = dut.current * (dut.fault ? 0.09 : 0.02);
    return { value: dc, period: 0.0001,
        samples: Array.from({length: count}, (_, i) =>
            dc + peak * Math.sin(i * Math.PI / 8)) };
}
