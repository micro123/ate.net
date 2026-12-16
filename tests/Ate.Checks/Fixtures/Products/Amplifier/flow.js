const cfg = require("fixture.json");

async function flow(station, serial) {
    for (const hz of cfg.tones) {
        await ate.device("source").read("set", hz, {
            label:"激励 " + hz + "Hz", low:hz, high:hz,
            delayMs:hz === 250 && serial.includes("-WAIT-") ? 5000 : 0, timeoutMs:7000
        });
        for (const side of ["L","R"]) {
            await ate.device(side).read("sample", hz, {
                label:"增益 " + side + " " + hz + "Hz", item:"gain"+side, unit:"dB", low:19, high:21
            });
        }
        const analyzer = ate.device("analyzer");
        await analyzer.read("analyze", hz, {
            label:"声道差 " + hz + "Hz", item:"balance", unit:"dB", low:0, high:0.3
        });
        if (hz === 1000) await ate.sequence("distortion");
    }
    await ate.sequence("band");
}
