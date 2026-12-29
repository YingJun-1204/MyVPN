// MyVPN managed extension v1
function main(c, profileName) {
 const p = __PLAN__;
 const groups = c['proxy-groups'] || [];
 if (!groups.some(g=>g.name===p.main) || groups.some(g=>g.name==='MyVPN-Chrome')) return c;
 const nodes = (c.proxies||[]).map(x=>x.name).filter(n=>!n.startsWith('MyVPN-'));
 for (const g of p.groups) {
   const missing = !g.base.includes(g.want) && !nodes.includes(g.want);
   const all = missing ? ['REJECT'] : [g.want].concat(g.base,nodes).filter((v,i,a)=>a.indexOf(v)===i);
   groups.push({name:g.name,type:'select',proxies:all,hidden:true});
 }
 c['rule-providers']=Object.assign({},c['rule-providers']||{},p.providers);
 c['sub-rules']=Object.assign({},c['sub-rules']||{},p.sub);
 c.proxies.push(p.relay);
 const rules=(c.rules||[]).map(r=>{
   const parts=r.split(',');
   const idx=parts.length-(parts[parts.length-1]==='no-resolve'?2:1);
   if(parts[idx]===p.main)parts[idx]=p.relay.name;
   return parts.join(',');
 });
 c.rules=p.top.concat(rules);
 return c;
}
