/** Run with node Tools/serve-webgl.cjs [Builds/WebGL] [port]. Only listens on localhost. */
const fs = require('node:fs'), path = require('node:path');
const root = fs.realpathSync(process.argv[2] || 'Builds/WebGL');
if (!fs.existsSync(path.join(root,'index.html')) || !fs.existsSync(path.join(root,'Build'))) throw new Error('Expected Unity WebGL output');
const types = {'.js':'text/javascript','.wasm':'application/wasm','.html':'text/html; charset=utf-8','.css':'text/css','.json':'application/json','.png':'image/png','.ico':'image/x-icon'};
const port = Number(process.argv[3] || 18775);
require('node:http').createServer((req,res)=>{
  try {
    let name = decodeURIComponent(new URL(req.url,'http://localhost').pathname);
    if(name === '/') name = '/index.html';
    const file = fs.realpathSync(path.join(root,name));
    if(!file.startsWith(root+path.sep) || !fs.statSync(file).isFile()) throw Error();
    const encoding = file.endsWith('.gz') ? 'gzip' : file.endsWith('.br') ? 'br' : null;
    if(encoding) res.setHeader('Content-Encoding',encoding);
    res.setHeader('Cache-Control','no-store');
    res.setHeader('Content-Type',types[path.extname(encoding ? file.slice(0,-3) : file)] || 'application/octet-stream');
    res.setHeader('Content-Length',fs.statSync(file).size);
    console.log(new Date().toISOString(),name);
    fs.createReadStream(file).on('error',()=>res.destroy()).pipe(res);
  } catch { res.writeHead(404); res.end(); }
}).listen(port,'127.0.0.1',()=>console.log('http://127.0.0.1:'+port+'/'));
