import { createSecureServer } from 'node:http2'
import { execFileSync } from 'node:child_process'
import { randomBytes, randomInt } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { networkInterfaces } from 'node:os'
import { join } from 'node:path'

const address = process.argv[2]
if (!Object.values(networkInterfaces()).flat().some(i => i.address === address) ||
    !/^(127\.0\.0\.1$|192\.168\.|10\.|172\.(1[6-9]|2\d|3[01])\.)/.test(address))
  throw Error('Select a local private IPv4 address.')

const pfx = Buffer.from(execFileSync('powershell.exe', ['-NoProfile', '-File',
  join(import.meta.dirname, 'Certificate.ps1'), address], { windowsHide:true }).toString().trim(), 'base64')
const server = createSecureServer({ pfx, passphrase:'', allowHTTP1:true })
const page = readFileSync(join(import.meta.dirname, 'index.html'))
const pin = String(randomInt(100000, 1000000))
const origin = 'https://' + address + ':8443'
let token, attempts = 0, last = -1, activeUntil = 0
let waiting, latest
let sound, rate, pcm = Buffer.alloc(0)
let feed, blocked=false, sent=0, acknowledged=0, fast=false
// Positive lengths contain JPEGs. Negative lengths contain a sample rate and PCM16.
let bytes = Buffer.alloc(0)
process.stdin.on('end', () => process.exit())
process.stdin.on('data', chunk => {
  bytes = Buffer.concat([bytes, chunk])
  while (bytes.length >= 4) {
    const length = bytes.readInt32LE()
    const size = Math.abs(length)
    if (size > 8*1024*1024) process.exit(1)
    if (bytes.length < 4+size) break
    const packet = bytes.subarray(4, 4+size)
    bytes = bytes.subarray(4+size)
    if (length < 0) {
      const hz = packet.readUInt32LE()
      if (hz !== rate) pcm = Buffer.alloc(0)
      rate = hz
      // Drop the oldest samples when a phone falls more than 150 ms behind.
      pcm = Buffer.concat([pcm,packet.subarray(4)]).subarray(-Math.ceil(rate*.15)*4)
      deliverAudio()
    } else {
      latest = packet
      deliver()
    }
  }
})
function deliver() {
  if (feed) {
    if (!latest || blocked || sent-acknowledged>=2) return
    sent++
    push(latest, false)
    latest = null
    return
  }
  if (!waiting || !latest) return
  waiting.setHeader('Content-Type','image/jpeg')
  waiting.end(latest)
  waiting = latest = null
}
function deliverAudio() {
  if (feed) {
    if (blocked || !pcm.length) return
    const data = Buffer.allocUnsafe(4+pcm.length)
    data.writeUInt32LE(rate)
    pcm.copy(data,4)
    push(data,true)
    pcm = Buffer.alloc(0)
    return
  }
  if (!sound || !pcm.length) return
  sound.setHeader('Content-Type','application/octet-stream')
  sound.setHeader('X-Sample-Rate',String(rate))
  sound.end(pcm)
  pcm = Buffer.alloc(0)
  sound = null
}
function push(data,audio) {
  const header = Buffer.allocUnsafe(4)
  header.writeInt32LE(audio ? -data.length : data.length)
  feed.write(header)
  blocked = !feed.write(data)
}

server.on('request', (req,res) => {
  res.setHeader('Cache-Control','no-store')
  res.setHeader('Content-Security-Policy',"default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:; frame-ancestors 'none'")
  const reject = code => { res.statusCode = code; res.end() }
  if (req.method === 'GET' && req.url === '/') {
    res.setHeader('Content-Type','text/html; charset=utf-8')
    return res.end(page)
  }
  if (req.method === 'GET' && req.url === '/manifest.webmanifest') {
    res.setHeader('Content-Type','application/manifest+json')
    return res.end(JSON.stringify({name:'Phone Play',start_url:'/',display:'standalone',
      orientation:'landscape',background_color:'#000000',theme_color:'#000000'}))
  }
  if (req.method !== 'POST' || req.headers.origin !== origin) return reject(403)
  if (req.url === '/pair') {
    if (Date.now() < activeUntil) return reject(409)
    if (attempts >= 8) return reject(429)
    if (req.headers['x-pin'] !== pin) { attempts++; return reject(403) }
    token = randomBytes(24).toString('hex')
    last = -1
    activeUntil = Date.now()+2000
    waiting?.end()
    sound?.end()
    feed?.end()
    feed = null
    sound = null
    pcm = Buffer.alloc(0)
    waiting = latest = null
    return res.end(token)
  }
  if (!token || req.headers.authorization !== 'Bearer '+token) return reject(403)
  // A half-open stream would otherwise consume the polling client's frames and audio.
  if (feed && (req.url === '/frame' || req.url === '/audio')) {
    const stale = feed
    feed = null
    stale.end()
  }
  if (req.url === '/end') {
    token = null
    activeUntil = Infinity
    // Flush the acknowledgement before Unity closes the pipe and this process exits.
    res.statusCode = 202
    return res.end(() => console.log('END_SESSION'))
  }
  if (req.url === '/stream') {
    feed?.end()
    feed = res
    sent = acknowledged = 0
    blocked = false
    res.setHeader('Content-Type','application/octet-stream')
    res.flushHeaders()
    res.on('drain',()=>{
      if(feed !== res)return
      blocked=false
      deliverAudio()
      deliver()
    })
    res.on('close',()=>{if(feed===res)feed=null})
    deliverAudio()
    deliver()
    return
  }
  if (req.url === '/audio') {
    sound?.end()
    sound = res
    res.on('close', () => { if (sound === res) sound = null })
    return deliverAudio()
  }
  if (req.url === '/frame') {
    waiting?.end()
    waiting = res
    res.on('close', () => { if (waiting === res) waiting = null })
    return deliver()
  }
  if (req.url !== '/pad') return reject(404)
  const data = req.headers['x-pad'] || ''
  if (!/^\d{1,12},\d{1,5}(,-?\d{1,4}){6}$/.test(data)) return reject(400)
  const seq = Number(data.split(',',1)[0])
  if (seq > last) {
    last = seq
    activeUntil = Date.now()+2000
    const low = req.headers['x-quality']==='fast'
    if (fast!==low) {
      fast=low
      console.log(fast?'FAST':'HD')
    }
    const ack=Number(req.headers['x-frame'])
    if (Number.isSafeInteger(ack) && ack>acknowledged && ack<=sent) {
      acknowledged=ack
      deliver()
    }
    console.log(data.slice(data.indexOf(',')+1))
  }
  res.end()
})
server.listen(8443,address, () => console.log('PIN '+pin))
