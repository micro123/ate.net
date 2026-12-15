function evaluate(item, raw, argument, samples) {
    if (item === "span") return Math.max(...samples) - Math.min(...samples);
    if (item === "identity") return raw;
    throw new Error("Unknown item: " + item);
}
