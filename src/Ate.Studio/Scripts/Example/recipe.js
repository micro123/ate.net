function* flow(station, serial) {
    // All enabled steps in visual order. Use yield* recipe("group") for a subflow.
    yield* recipe();
}
