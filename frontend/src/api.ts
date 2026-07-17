export type Usage = { count:number; limit:number; percent:number; windowSeconds:number; resetAt:string; breakdown:{ipMasked:string;hits:number}[] };
export type StreamCallbacks = { onToken:(text:string)=>void; onDone:()=>void; onError:(message:string)=>void };

export async function getUsage(signal?:AbortSignal):Promise<Usage>{
  const response=await fetch('/api/usage',{signal,headers:{Accept:'application/json'}});
  if(!response.ok) throw new Error('Usage information is temporarily unavailable.');
  return response.json();
}

export async function streamChat(message:string,conversationId:string,callbacks:StreamCallbacks,signal:AbortSignal){
  const response=await fetch('/api/chat',{method:'POST',headers:{'Content-Type':'application/json','Accept':'text/event-stream'},body:JSON.stringify({message,conversationId}),signal});
  if(!response.ok){ const body=await response.json().catch(()=>({message:'Unable to send your message.'})); throw new Error(body.message); }
  if(!response.body) throw new Error('The AI response stream could not be opened.');
  const reader=response.body.getReader(); const decoder=new TextDecoder(); let buffer='';
  while(true){ const {done,value}=await reader.read(); if(done) break; buffer+=decoder.decode(value,{stream:true}); const events=buffer.split('\n\n'); buffer=events.pop()??'';
    for(const raw of events){ const lines=raw.split('\n'); const event=lines.find(x=>x.startsWith('event:'))?.slice(6).trim(); const data=lines.find(x=>x.startsWith('data:'))?.slice(5).trim(); if(!data) continue; const payload=JSON.parse(data); if(event==='token') callbacks.onToken(payload.text); else if(event==='done') callbacks.onDone(); else if(event==='error') callbacks.onError(payload.message); }
  }
}
