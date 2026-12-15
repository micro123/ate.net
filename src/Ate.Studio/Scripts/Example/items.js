// Convert the raw driver reading into the value used for limits.
function evaluate(item, raw, argument) {
    switch (item) {
        case "identity": return raw;
        case "errorPct": return 100 * (raw - argument) / argument;
        default: throw new Error("Unknown item: " + item);
    }
}
