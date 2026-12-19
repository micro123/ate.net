module.exports = {
    setRelay({closed}) {
        scpi.command(closed ? "RELAY ON" : "RELAY OFF");
        return {};
    },
    openRelay() {
        scpi.command("RELAY OFF");
        return {};
    },
    readRelay() {
        return {closed: scpi.query("RELAY?") === "1"};
    }
};
