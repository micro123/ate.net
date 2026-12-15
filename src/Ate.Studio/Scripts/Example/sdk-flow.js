async function flow(station, serial) {
    const load = ate.device("load");
    await load.read("set", 1, { label: "加载", low: 1, high: 1, delayMs: 20, timeoutMs: 1500 });
    const dc = await ate.run("输出电压", 0, { low: 4.95, high: 5.05 });
    const pulse = await ate.device("scope").read("capture", 128, {
        label: "峰峰值", item: "peakToPeak", unit: "V", low: 0, high: 0.1
    });
    if (pulse.waveform.samples.length !== 128 || pulse.waveform.period !== 0.0001)
        throw new Error("Unexpected sample clock");
    await load.read("set", 0, { label: "卸载", low: 0, high: 0 });
}
