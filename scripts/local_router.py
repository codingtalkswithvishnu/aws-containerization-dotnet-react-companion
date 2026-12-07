"""Local-only strangler facade; fixed reviewed routes, no cloud hosting claim."""
import argparse,json,urllib.request,urllib.error
from http.server import BaseHTTPRequestHandler,ThreadingHTTPServer
from urllib.parse import urlsplit
from pathlib import Path

p=argparse.ArgumentParser();p.add_argument('routes',type=Path);p.add_argument('--port',type=int,default=5090);args=p.parse_args()
routes=json.loads(args.routes.read_text())
for destination in routes.values():
    url=urlsplit(destination)
    if url.scheme!='http' or url.hostname not in ['127.0.0.1','localhost']:raise ValueError('This facade is restricted to local learning targets')
class Handler(BaseHTTPRequestHandler):
    def forward(self):
        target=routes['catalog' if self.path.split('?')[0].startswith('/api/products') else 'orders']
        size=int(self.headers.get('Content-Length','0'))
        if size>16384:self.send_error(413);return
        headers={k:v for k,v in self.headers.items() if k.lower() in ['authorization','content-type','idempotency-key','x-demo-user','x-demo-role','traceparent']}
        request=urllib.request.Request(target.rstrip('/')+self.path,data=self.rfile.read(size) if size else None,headers=headers,method=self.command)
        try:response=urllib.request.urlopen(request,timeout=5)
        except urllib.error.HTTPError as error:response=error
        except (urllib.error.URLError,TimeoutError):self.send_error(503);return
        with response:
            body=response.read();self.send_response(response.status);self.send_header('Content-Type',response.headers.get('Content-Type','application/json'));self.send_header('Content-Length',str(len(body)))
            for name in ['X-Trace-Id','Cache-Control']:
                if response.headers.get(name):self.send_header(name,response.headers[name])
            self.end_headers();self.wfile.write(body)
    do_GET=do_POST=do_PUT=do_PATCH=forward
ThreadingHTTPServer(('127.0.0.1',args.port),Handler).serve_forever()
