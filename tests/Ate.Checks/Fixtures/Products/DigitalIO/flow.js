const cfg = require("fixture.json");

async function flow(station, serial) {
    const output = ate.device("output"), input = ate.device("input");
    for (const word of cfg.patterns) {
        const bits = word.toString(2).padStart(8, "0");
        await output.read("write", word, {label:"输出 " + bits, low:word, high:word,
            delayMs:word === 0 && serial.includes("-WAIT-") ? 5000 : 0, timeoutMs:7000});
        await input.read("sample", 0, {label:"回环 " + bits, item:"decode", low:word, high:word});
    }
    await output.read("write", 0, {label:"输出清零", low:0, high:0});
    for (let i = 0; i < 8; ++i)
        await ate.device("logic").read("edge", i, {label:"传播延时 D" + i, item:"delay", unit:"us", low:5, high:15});
    await ate.sequence("contact");
}
