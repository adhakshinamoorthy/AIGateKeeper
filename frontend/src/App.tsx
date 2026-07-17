import { FormEvent, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { getUsage, streamChat, type Usage } from './api';

type Message={id:string;role:'user'|'assistant';text:string;error?:boolean};
const initial:Usage={count:0,limit:15,percent:0,windowSeconds:60,resetAt:new Date(0).toISOString(),breakdown:[]};
const greeting:Message={id:'greeting',role:'assistant',text:"Hello! Ask me anything. This AI quota is shared by everyone here, and the live meter shows when it's busy."};

function useCountdown(resetAt:string){ const [now,setNow]=useState(0); useEffect(()=>{const tick=()=>setNow(Date.now());const first=setTimeout(tick,0);const timer=setInterval(tick,1000);return()=>{clearTimeout(first);clearInterval(timer)}},[]); return now===0?0:Math.max(0,Math.ceil((new Date(resetAt).getTime()-now)/1000)); }
const formatSeconds=(seconds:number)=>`${String(Math.floor(seconds/60)).padStart(2,'0')}:${String(seconds%60).padStart(2,'0')}`;

export default function App(){
  const [usage,setUsage]=useState(initial); const [messages,setMessages]=useState<Message[]>([greeting]); const [input,setInput]=useState(''); const [busy,setBusy]=useState(false); const [notice,setNotice]=useState(''); const conversationId=useMemo(()=>crypto.randomUUID(),[]); const endRef=useRef<HTMLDivElement>(null); const active=useRef<AbortController|null>(null); const seconds=useCountdown(usage.resetAt); const limited=usage.count>=usage.limit&&seconds>0;
  const refresh=useCallback(async()=>{try{setUsage(await getUsage())}catch{setNotice('Live usage is temporarily unavailable. Chat may still work.')}},[]);
  useEffect(()=>{const first=setTimeout(refresh,0);const timer=setInterval(refresh,4000);return()=>{clearTimeout(first);clearInterval(timer)}},[refresh]);
  useEffect(()=>{endRef.current?.scrollIntoView({behavior:'smooth'})},[messages]);
  useEffect(()=>()=>active.current?.abort(),[]);

  async function send(event:FormEvent){event.preventDefault();const message=input.trim();if(!message||busy||limited)return;setInput('');setNotice('');setBusy(true);const assistantId=crypto.randomUUID();setMessages(old=>[...old,{id:crypto.randomUUID(),role:'user',text:message},{id:assistantId,role:'assistant',text:''}]);const controller=new AbortController();active.current=controller;
    try{await streamChat(message,conversationId,{onToken:text=>setMessages(old=>old.map(item=>item.id===assistantId?{...item,text:item.text+text}:item)),onDone:()=>{},onError:error=>setMessages(old=>old.map(item=>item.id===assistantId?{...item,text:error,error:true}:item))},controller.signal)}catch(error){const text=error instanceof Error?error.message:'Unable to send your message.';setMessages(old=>old.map(item=>item.id===assistantId?{...item,text,error:true}:item));}finally{setBusy(false);active.current=null;refresh();}
  }
  const retry=(message:Message)=>{setInput(message.text);document.querySelector<HTMLInputElement>('#chat-input')?.focus()};
  return <div className="app-shell">
    <header><div className="brand"><span className="status-dot"/>AI GateKeeper <small>via GitHub Models</small></div><span className="anonymous">NO SIGN-IN REQUIRED</span></header>
    <main>
      <section className="chat" aria-label="Chat conversation"><div className="messages" aria-live="polite">{messages.map(message=><article key={message.id} className={`message ${message.role} ${message.error?'error':''}`}><span>{message.role==='user'?'YOU':'ASSISTANT'}</span>{message.text||<i className="typing">Thinking…</i>}{message.error&&<button className="retry" onClick={()=>retry(messages[messages.findIndex(x=>x.id===message.id)-1])}>Retry</button>}</article>)}<div ref={endRef}/></div>
        <form className={`composer ${limited?'limited':''}`} onSubmit={send}><div><label className="sr-only" htmlFor="chat-input">Message</label><textarea id="chat-input" value={input} onChange={e=>setInput(e.target.value)} onKeyDown={e=>{if(e.key==='Enter'&&!e.shiftKey){e.preventDefault();e.currentTarget.form?.requestSubmit()}}} placeholder={limited?'Shared limit reached':'Type your message…'} maxLength={4000} disabled={busy||limited}/><button disabled={!input.trim()||busy||limited}>{busy?'Generating…':'Send'}</button></div><p>{limited?`Limit reached — resets in ${formatSeconds(seconds)}`:`${usage.count} of ${usage.limit} shared requests used this window`}</p></form>
      </section>
      <aside><h2>Shared usage</h2><section className="meter-card"><div className="reservoir" role="progressbar" aria-valuenow={usage.count} aria-valuemin={0} aria-valuemax={usage.limit}><div style={{height:`${Math.min(100,usage.percent)}%`}}/></div><div><strong>{usage.count}<small>/{usage.limit}</small></strong><p>requests used · <em>{usage.percent}%</em></p></div></section><section className="reset"><span>Resets in</span><strong>{formatSeconds(seconds)}</strong></section>
        <details open><summary>Usage by IP (this window)<span>›</span></summary>{usage.breakdown.length?usage.breakdown.map(row=><div className="ip-row" key={row.ipMasked}><code>{row.ipMasked}</code><i><b style={{width:`${Math.min(100,row.hits/Math.max(1,usage.count)*100)}%`}}/></i><strong>{row.hits}</strong></div>):<p className="empty">No recorded requests yet.</p>}</details>{notice&&<p className="notice">{notice}</p>}<p className="explain">This is a <b>global</b> limit shared by every visitor—not per person. Masked IP totals explain when it’s busy, without exposing full addresses.</p></aside>
    </main>
  </div>;
}
