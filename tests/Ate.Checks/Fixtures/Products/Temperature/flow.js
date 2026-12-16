async function flow(station, serial) {
    await ate.device("serial").read("identify", 0, {
        label:"通信 CRC", low:37, high:37, delayMs:serial.includes("-WAIT-") ? 5000 : 0, timeoutMs:7000
    });
    for (const [t, name, item, unit, low, high] of [
        [0, "零点码", "zero", "count", 1800, 2200],
        [100, "满量程跨度", "span", "count", 9000, 13000],
        [50, "中点线性偏差", "linearity", "°C", -0.15, 0.15],
        [25, "校准后温度", "temperature", "°C", 24.85, 25.15]
    ]) {
        await ate.device("bath").read("set", t, {label:"温槽 " + t + "°C", low:t, high:t});
        for (let i = 0; i < 4; ++i)
            await ate.device("converter").read("read", i, {label:name + " CH" + (i+1), item, unit, low, high});
    }
    await ate.sequence("response");
}
