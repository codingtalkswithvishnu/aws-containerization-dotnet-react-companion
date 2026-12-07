import React,{useEffect,useState} from 'react';
import{createRoot}from'react-dom/client';
import{signIn,finishSignIn}from'./oauth';
import'./style.css';
function App(){
 const[config,setConfig]=useState(null),[token,setToken]=useState(null),[user,setUser]=useState(__STAFF__?'operator':'alice');
 const[products,setProducts]=useState([]),[orders,setOrders]=useState([]),[notice,setNotice]=useState(''),[busy,setBusy]=useState(false),[draft,setDraft]=useState(null);
 const[quantity,setQuantity]=useState(1);const[pending,setPending]=useState(null);
 useEffect(()=>{fetch(import.meta.env.BASE_URL+'config.json').then(r=>{if(!r.ok)throw new Error('Configuration unavailable');return r.json();}).then(async c=>{setConfig(c);setToken(await finishSignIn(c));}).catch(e=>setNotice(e.message));},[]);
 async function api(path,method='GET',body,key){
   const headers={};if(config.demoAuth){headers['X-Demo-User']=user;if(__STAFF__)headers['X-Demo-Role']='staff';}else if(token)headers.Authorization='Bearer '+token;
   if(body)headers['Content-Type']='application/json';if(key)headers['Idempotency-Key']=key;
   const response=await fetch(config.apiBase+path,{method,headers,body:body?JSON.stringify(body):undefined});
   if(!response.ok){let message=`Request failed (${response.status})`;try{message=(await response.json()).error||message;}catch{}throw new Error(message);}
   return response.status===204?null:response.json();
 }
 async function refresh(){setProducts(await api('/api/products'));if(config.demoAuth||token)setOrders(await api('/api/orders'));}
 useEffect(()=>{if(config)refresh().catch(e=>setNotice(e.message));},[config,token,user]);
 async function act(action){setBusy(true);setNotice('');try{await action();await refresh();}catch(e){setNotice(e.message);}finally{setBusy(false);}}
 async function buy(product){
   // Keep the same identity after an ambiguous network result. A changed request needs an explicit reset.
   const request={sku:product.sku,quantity:Number(quantity)};
   const attempt=pending||{key:crypto.randomUUID(),request};
   if(JSON.stringify(attempt.request)!==JSON.stringify(request))throw new Error('Resolve or clear the pending request before changing the order.');
   setPending(attempt);const result=await api('/api/orders','POST',attempt.request,attempt.key);setPending(null);setNotice(`Order ${result.id} submitted. Total ${money(result.totalCents)}.`);
 }
 const money=cents=>new Intl.NumberFormat('en',{style:'currency',currency:'USD'}).format(cents/100);
 if(!config)return <main><h1>Everyday Shop</h1><p role="status">{notice||'Loading…'}</p></main>;
 return <><header><span className="brand">Everyday Shop</span><span>{__STAFF__?'Staff workspace':'Customer storefront'}</span></header><main>
 <h1>{__STAFF__?'Keep the shop moving':'Useful things, simply ordered'}</h1>
 <p className="intro">{__STAFF__?'Maintain the catalog and follow each order through acceptance and dispatch.':'Browse our small catalog and follow your order from submission to dispatch.'}</p>
 <section className="identity"><h2>{config.demoAuth?'Local learning identity':'Your account'}</h2>{config.demoAuth?<label>Synthetic user <input value={user} onChange={e=>setUser(e.target.value)} maxLength="80"/></label>:token?<button onClick={()=>{setToken(null);setOrders([]);}}>Sign out locally</button>:<button onClick={()=>signIn(config).catch(e=>setNotice(e.message))}>Sign in</button>}</section>
 <p role="status" aria-live="polite">{notice}</p>
 <section><h2>Catalog</h2>{!__STAFF__&&<label>Quantity <input type="number" min="1" max="50" value={quantity} onChange={e=>setQuantity(e.target.value)}/></label>}<div className="grid">{products.map(p=><article key={p.sku}><span className="sku">{p.sku}</span><h3>{p.name}</h3><p>{p.description}</p><strong>{money(p.priceCents)}</strong><p>{p.available?'Available':'Unavailable'}</p>{__STAFF__?<><button disabled={busy} onClick={()=>act(()=>api('/api/products/'+encodeURIComponent(p.sku),'PUT',{...p,available:!p.available}))}>{p.available?'Pause product':'Make available'}</button><button disabled={busy} onClick={()=>setDraft({product:p,text:p.description,reviewRequired:false})}>Edit description</button>{config.draftsEnabled&&<button disabled={busy} onClick={()=>act(async()=>setDraft({product:p,...await api('/api/products/'+encodeURIComponent(p.sku)+'/description-draft','POST',{})}))}>Draft a description</button>}</>:<button disabled={busy||!p.available||(!config.demoAuth&&!token)} onClick={()=>act(()=>buy(p))}>Place order</button>}</article>)}</div></section>
 {pending&&<aside><p>A request may still need reconciliation. Retry the same product and quantity with its existing key.</p><button onClick={()=>setPending(null)}>Clear after checking orders</button></aside>}
 {draft&&<section><h2>{draft.reviewRequired?'Review the suggested description':'Edit the product description'}</h2><p>Check every statement against known product facts before saving.</p><textarea rows="5" value={draft.text} onChange={e=>setDraft({...draft,text:e.target.value})}/><button disabled={busy} onClick={()=>act(async()=>{await api('/api/products/'+encodeURIComponent(draft.product.sku),'PUT',{...draft.product,description:draft.text});setDraft(null);})}>{draft.reviewRequired?'Save reviewed description':'Save description'}</button><button onClick={()=>setDraft(null)}>Discard</button></section>}
 <section><h2>{__STAFF__?'Orders':'Your orders'}</h2><button disabled={busy} onClick={()=>act(refresh)}>Refresh</button>{orders.length===0?<p>No orders to display.</p>:orders.map(o=><article key={o.id}><h3>{o.productName}</h3><p>{o.id}</p><p>{o.quantity} × {money(o.unitPriceCents)} · {money(o.totalCents)}</p><p>{o.status} · version {o.version}</p>{__STAFF__&&o.status==='Submitted'&&<button disabled={busy} onClick={()=>act(()=>api('/api/orders/'+o.id,'PATCH',{status:'Accepted',expectedVersion:o.version}))}>Accept</button>}{__STAFF__&&o.status==='Accepted'&&<button disabled={busy} onClick={()=>act(()=>api('/api/orders/'+o.id,'PATCH',{status:'Dispatched',expectedVersion:o.version}))}>Mark dispatched</button>}{o.status==='Submitted'&&<button disabled={busy} onClick={()=>act(()=>api('/api/orders/'+o.id,'PATCH',{status:'Cancelled',expectedVersion:o.version}))}>Cancel</button>}</article>)}</section>
 </main><footer>Synthetic learning application · Prices are illustrative USD amounts.</footer></>;
}
createRoot(document.getElementById('root')).render(<App/>);
