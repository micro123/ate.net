const cfg = require("fixture.json");

async function flow(station, serial) {
    await ate.device("source").read("set", 9, {
        label: "上电", low: 9, high: 9, delayMs: serial.includes("-WAIT-") ? 5000 : 0, timeoutMs: 7000
    });
    await ate.sequence("power");
    for (const v of cfg.inputs) {
        await ate.device("source").read("set", v, {label: "输入 " + v + "V", item:"input", low:v, high:v});
        for (const a of cfg.loads) {
            const label = v + "V / " + a + "A";
            await ate.device("load").read("set", a, {label:"加载 " + label, item:"load", low:a, high:a});
            await ate.device("meter").read("voltage", 0, {label:"输出 " + label, item:"output", low:4.88, high:5.08});
            await ate.device("ammeter").read("current", 0, {
                label:"效率 " + label, item:"efficiency", unit:"%", low:89, high:100
            });
        }
        await ate.device("scope").read("ripple", 0, {
            label:"满载纹波 " + v + "V", item:"millivolts", unit:"mV", low:0, high:45
        });
    }
    await ate.device("load").read("set", 0, {label:"卸载", low:0, high:0});
}
