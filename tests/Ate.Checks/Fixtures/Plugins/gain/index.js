const scale = require('plugin:scale');
const range = require('./range.json');
module.exports = raw => scale(raw) * range.factor;
