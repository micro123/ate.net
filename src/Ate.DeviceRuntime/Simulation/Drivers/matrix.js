module.exports = {
    selectRoute({route}) {
        scpi.command("ROUT:CLOS " + route.row + "," + route.column);
        return {};
    },
    openAll() {
        scpi.command("ROUT:OPEN:ALL");
        return {};
    },
    readRoute() {
        const address = Number(scpi.query("ROUT:ADDR?"));
        return {address, closed: address !== 0};
    }
};
