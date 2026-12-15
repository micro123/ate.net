// test(label, command, argument, item, unit, low, high)
function* flow(station, serial) {
    for (const amps of [0, 0.5, 1]) {
        yield test("负载设定", "load", amps, "identity", "A", amps, amps);

        const reading = yield test("输出电压", "voltage", 0,
            "identity", "V", 4.95, 5.05);

        if (!reading.pass) {
            yield test("偏差复核", "voltage", 5,
                "errorPct", "%", -1, 1);
            break;
        }
    }
}
