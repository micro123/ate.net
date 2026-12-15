// A virtual 5 V supply. The load setting lasts for this run only.
let load = 0;

function exchange(command, argument, station) {
    const resistance = station === "D" ? 0.18 : 0.03;
    switch (command) {
        case "load":
            load = argument;
            return load;
        case "voltage":
            return 5.01 - resistance * load;
        default:
            throw new Error("Unknown operation: " + command);
    }
}
