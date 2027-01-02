import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { connect } from 'node:http2'
import assert from 'node:assert/strict'
import { runInNewContext } from 'node:vm'

const host = spawn(process.execPath,['server.mjs','127.0.0.1'],{cwd:import.meta.dirname,stdio:['pipe','pipe','inherit']})
const origin = 'https://127.0.0.1:8443'
const timer=setTimeout(()=>{host.kill();process.exit(1)},12000)
let client
try {
  const pin = (await once(host.stdout,'data'))[0].toString().trim().slice(4)
  assert.match(pin,/^\d{6}$/)
  client=connect(origin,{rejectUnauthorized:false})
  async function request(path,headers={}) {
    const req=client.request({':method':path==='/'?'GET':'POST',':path':path,origin,...headers})
    req.end()
    const [h]=await once(req,'response')
    const chunks=[]
    for await(const c of req)chunks.push(c)
    return [h[':status'],Buffer.concat(chunks).toString()]
  }
  const page=(await request('/'))[1]
  // Exercise the actual client poll with a standard controller, then disconnect it.
  const packets = []
  const buttons = Array.from({length:16}, (_,i)=>({value:i===2?1:i===7?.75:0}))
  let gamepad = {connected:true, axes:[-1,0,.5,0], buttons}
  const elements = {}
  let wall=0
  const context = {
    AbortController,
    performance:{now:()=>wall},
    window:{},
    document:{getElementById:id=>elements[id]??={style:{}},querySelector:()=>({})},
    setTimeout:()=>{},clearTimeout:()=>{},
    navigator:{getGamepads:()=>[null,gamepad]},
    requestAnimationFrame:()=>{},
    fetch:async (_,opts)=>{packets.push(opts.headers['X-Pad']);return {status:200}}
  }
  runInNewContext(page.split('<script>')[1].split('</script>')[0],context)
  elements.fit.onclick()
  assert.equal(elements.screen.style.objectFit,'cover')
  elements.fit.onclick()
  assert.equal(elements.screen.style.objectFit,'contain')
  let fullscreen=false
  context.document.documentElement={requestFullscreen:()=>{fullscreen=true}}
  context.document.fullscreenEnabled=true
  await elements.full.onclick()
  assert.equal(fullscreen,true)
  context.document.fullscreenEnabled=false
  await elements.full.onclick()
  assert.ok(!page.includes("webkitEnterFullscreen"))
  assert.match(runInNewContext('tip',context), /Home Screen/)
  const stereo=[new Float32Array(2),new Float32Array(2)]
  let start
  context.mockAudio={
    state:'running',currentTime:1,
    createBuffer:(_,frames,rate)=>({duration:frames/rate,getChannelData:c=>stereo[c]}),
    createBufferSource:()=>({connect:()=>{},start:t=>{start=t}})
  }
  runInNewContext('ctx=mockAudio; schedule(new Int16Array([16384,-16384,0,-32768]),48000)',context)
  assert.deepEqual([...stereo[0]],[.5,0])
  assert.deepEqual([...stereo[1]],[-.5,-1])
  assert.equal(start,1.045)
  let resumes=0
  context.mockAudio.state='interrupted'
  context.mockAudio.resume=async()=>{resumes++;context.mockAudio.state='running'}
  context.document.onvisibilitychange()
  assert.equal(resumes,1)
  context.mockAudio.state='interrupted'
  context.audioStateChanged()
  assert.equal(resumes,2)
  context.mockAudio.currentTime=0
  context.schedule([1,2],48000)
  assert.equal(start,.045)
  let closed=0
  context.mockAudio.close=async()=>{closed++}
  context.AudioContext=class {
    state='running'
    currentTime=0
    createGain(){return {gain:{},connect(){}}}
    async resume(){}
  }
  wall=1600
  context.schedule([1,2],48000)
  assert.equal(closed,1)
  runInNewContext('ctx=mockAudio',context)
  runInNewContext('muted=true',context)
  context.mockAudio.state='suspended'
  context.window.onpageshow()
  assert.equal(resumes,2)
  context.poll(200)
  gamepad = null
  context.poll(220)
  assert.deepEqual(packets,['1,132,-1000,0,500,0,0,750','2,0,0,0,0,0,0,0'])
  elements.quality.onclick()
  assert.equal(elements.quality.textContent,'540p')
  elements.quality.onclick()
  assert.equal(elements.quality.textContent,'720p')
  // Simulate hung controller requests, a missing image load callback and audio-only traffic.
  const recovery={...context,URL,Blob,window:{},document:{...context.document,getElementById:()=>({})}}
  const deadlines=[]
  recovery.setTimeout=(fn,ms)=>{if(ms===1200)deadlines.push(fn)}
  recovery.fetch=(_,opts)=>new Promise((_,reject)=>opts.signal.onabort=()=>reject(Error('timeout')))
  runInNewContext(page.split('<script>')[1].split('</script>')[0],recovery)
  for(let i=0;i<3;i++)recovery.send('0,0,0,0,0,0,0')
  assert.equal(deadlines.length,3)
  deadlines.forEach(fn=>fn())
  await new Promise(resolve=>setImmediate(resolve))
  assert.equal(runInNewContext('inflight',recovery),0)
  recovery.display(new Blob(['old']))
  const oldUrl=runInNewContext('imageUrl',recovery)
  wall+=1300
  recovery.display(new Blob(['fresh']))
  assert.notEqual(runInNewContext('imageUrl',recovery),oldUrl)
  URL.revokeObjectURL(runInNewContext('imageUrl',recovery))
  let check,signal,reads=0
  recovery.setInterval=fn=>{check=fn}
  recovery.fetch=async(path,opts)=>{
    if(path!=='/stream')throw Error('polling')
    signal=opts.signal
    return {ok:true,body:{getReader:()=>({read:async()=>{
      if(reads++){check();return {done:true}}
      wall+=3000
      return {value:Uint8Array.of(248,255,255,255,128,187,0,0,0,0,0,0)}
    }})}}
  }
  recovery.clearInterval=()=>assert.equal(signal.aborted,true)
  await recovery.stream()
  assert.equal((await request('/pair',{'x-pin':'000000'}))[0],403)
  assert.equal((await request('/frame'))[0],403)
  assert.equal((await request('/audio'))[0],403)
  assert.equal((await request('/stream'))[0],403)
  assert.equal((await request('/end'))[0],403)
  const [status,token]=await request('/pair',{'x-pin':pin})
  assert.equal(status,200)
  const auth={authorization:'Bearer '+token}
  assert.equal((await request('/pad',{...auth,'x-pad':'bad'}))[0],400)
  const input=once(host.stdout,'data')
  assert.equal((await request('/pad',{...auth,'x-pad':packets[0]}))[0],200)
  assert.equal((await input)[0].toString().trim(),packets[0].slice(2))
  const frame=request('/frame',auth)
  const audio=request('/audio',auth)
  // Interleave one stereo audio packet with a fragmented JPEG.
  const header=Buffer.alloc(8)
  header.writeInt32LE(-8)
  header.writeUInt32LE(48000,4)
  host.stdin.write(header)
  host.stdin.write(Buffer.from([1,2,3,4]))
  host.stdin.write(Buffer.from([3,0]))
  host.stdin.write(Buffer.from([0,0,65,66,67]))
  assert.deepEqual(await frame,[200,'ABC'])
  assert.deepEqual(await audio,[200,'\x01\x02\x03\x04'])
  const parsed=[]
  const read=context.packetReader((data,audio)=>parsed.push([audio,...data]))
  const stream=client.request({':method':'POST',':path':'/stream',origin,...auth})
  stream.end()
  await once(stream,'response')
  const complete=new Promise(resolve=>stream.on('data',chunk=>{
    for(const byte of chunk)read(Uint8Array.of(byte))
    if(parsed.length===4)resolve()
  }))
  // The third JPEG must be discarded when a fourth arrives before the phone acknowledges.
  host.stdin.write(Buffer.from([1,0,0,0,1, 1,0,0,0,2, 1,0,0,0,3, 1,0,0,0,4]))
  host.stdin.write(Buffer.concat([header,Buffer.from([1,2,3,4])]))
  while(parsed.length<3)await once(stream,'data')
  assert.deepEqual(parsed,[[false,1],[false,2],[true,...header.subarray(4),1,2,3,4]])
  assert.equal((await request('/pad',{...auth,'x-pad':packets[1],'x-frame':'2'}))[0],200)
  await complete
  assert.deepEqual(parsed[3],[false,4])
  // Switch to polling without requiring the old connection to close first.
  const finished=once(stream,'end')
  const fallback=request('/frame',auth)
  await finished
  host.stdin.write(Buffer.from([1,0,0,0,5]))
  assert.deepEqual(await fallback,[200,'\x05'])
  let messages=''
  host.stdout.on('data',b=>{messages+=b})
  await request('/pad',{...auth,'x-pad':'3,0,0,0,0,0,0,0','x-quality':'fast'})
  await request('/pad',{...auth,'x-pad':'4,0,0,0,0,0,0,0','x-quality':'hd'})
  while(!messages.includes('HD'))await once(host.stdout,'data')
  assert.match(messages,/FAST\r?\n0,0,0,0,0,0,0\r?\nHD/)
  assert.equal((await request('/end',{authorization:'Bearer invalid'}))[0],403)
  context.window.confirm=()=>false
  await elements.end.onclick()
  assert.equal(packets.length,2)
  context.window.confirm=()=>true
  context.fetch=async()=>({ok:false})
  await elements.end.onclick()
  assert.equal(elements.end.disabled,false)
  context.fetch=async(path,opts)=>{
    assert.equal(path,'/end')
    assert.equal(opts.method,'POST')
    const [status]=await request(path,{authorization:opts.headers.Authorization})
    assert.equal(status,202)
    return {ok:true}
  }
  context.sessionToken=token
  runInNewContext('token=sessionToken',context)
  const stop=once(host.stdout,'data')
  await elements.end.onclick()
  assert.equal(elements.ended.hidden,false)
  assert.equal(elements.tools.hidden,true)
  assert.equal((await stop)[0].toString().trim(),'END_SESSION')
  assert.equal((await request('/end',auth))[0],403)
  assert.equal((await request('/pair',{'x-pin':pin}))[0],409)
  client.close()
  host.stdin.end()
  assert.equal((await once(host,'exit'))[0],0)
  console.log('PASS: page syntax, pairing, access checks, controller packet, audio, split frame, cancel, retry, authenticated shutdown')
} finally {
  clearTimeout(timer)
  client?.destroy()
  host.kill()
}
