const encode=bytes=>btoa(String.fromCharCode(...bytes)).replaceAll('+','-').replaceAll('/','_').replaceAll('=','');
const callback=()=>location.origin+location.pathname;
export async function signIn(config){
  const verifier=encode(crypto.getRandomValues(new Uint8Array(32)));
  const state=encode(crypto.getRandomValues(new Uint8Array(24)));
  sessionStorage.setItem('shop-pkce',verifier);sessionStorage.setItem('shop-state',state);
  const challenge=encode(new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(verifier))));
  const url=new URL('/oauth2/authorize',config.authDomain);
  url.search=new URLSearchParams({response_type:'code',client_id:config.clientId,redirect_uri:callback(),scope:'openid',state,code_challenge:challenge,code_challenge_method:'S256'});
  location.assign(url);
}
export async function finishSignIn(config){
  const params=new URLSearchParams(location.search);if(!params.has('code'))return null;
  const savedState=sessionStorage.getItem('shop-state');const verifier=sessionStorage.getItem('shop-pkce');
  sessionStorage.removeItem('shop-state');sessionStorage.removeItem('shop-pkce');
  if(!savedState||params.get('state')!==savedState||!verifier)throw new Error('Sign-in could not be verified. Start again.');
  const response=await fetch(new URL('/oauth2/token',config.authDomain),{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},body:new URLSearchParams({grant_type:'authorization_code',client_id:config.clientId,redirect_uri:callback(),code:params.get('code'),code_verifier:verifier})});
  if(!response.ok)throw new Error('Sign-in failed.');
  const result=await response.json();history.replaceState(null,'',location.pathname);return result.access_token;
}
