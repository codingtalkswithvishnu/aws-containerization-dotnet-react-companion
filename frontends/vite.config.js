import {defineConfig} from 'vite';
export default defineConfig(({mode})=>({
  base: mode==='staff'?'/staff/':'/',
  define:{'__STAFF__':JSON.stringify(mode==='staff')},
  build:{outDir:`dist/${mode}`,emptyOutDir:true},
  server:{proxy:{'/api/products':process.env.CATALOG_URL||'http://127.0.0.1:5080','/config.json':process.env.CATALOG_URL||'http://127.0.0.1:5080','/staff/config.json':process.env.CATALOG_URL||'http://127.0.0.1:5080','/api/orders':process.env.ORDERS_URL||'http://127.0.0.1:5080'}}
}));
