// Bundles the web guest (index.js) with the mediasfu site's node_modules (mediasfu-reactjs 4.4.2, react, webpack).
//   node tools/webclient/build.cjs        env: MEDIASFU_NODE_MODULES (default C:/Users/addo1/Projects/mediasfu/node_modules)
const fs = require('fs');
const path = require('path');
const NM = process.env.MEDIASFU_NODE_MODULES || 'C:/Users/addo1/Projects/mediasfu/node_modules';
const webpack = require(NM + '/webpack');
fs.copyFileSync(path.join(NM, 'mediasfu-reactjs', 'dist', 'main.css'), path.join(__dirname, 'main.css'));
webpack({
  mode: 'development', devtool: false, context: __dirname, entry: './index.js',
  output: { path: __dirname, filename: 'bundle.js' },
  resolve: { modules: [NM] },
  performance: { hints: false },
}, (err, stats) => {
  if (err) { console.error(err); process.exit(1); }
  console.log(stats.toString({ all: false, errors: true, warnings: false, assets: true }));
  process.exit(stats.hasErrors() ? 1 : 0);
});
