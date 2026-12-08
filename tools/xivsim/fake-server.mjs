// A stand-in xivsim game server for developing the AnoMech bridge offline: geckos.io, the room's
// join handshake, ping/pong and the players' pipe updates echoed back, as xivsim does.
//
//   npm install @geckos.io/server@3
//   node tools/xivsim/fake-server.mjs [port] [password]
//
// Then join with the room link http://127.0.0.1...<port>...<password>.
import geckos from '@geckos.io/server'

const port = Number(process.argv[2] ?? 3000)
const password = process.argv[3] ?? 'devpassword'
const io = geckos({ portRange: { min: 50000, max: 50100 } })
let nextId = 1

io.onConnection(channel => {
  let id = null
  console.log(`connected ${channel.id}`)
  channel.on('password', given => {
    if (given !== password) return
    id = nextId++
    channel.emit('passOK', { t: 1200000, m: 'p1s' })
    channel.emit('setId', { id, players: [], d: true, ap: false, sa: false, kr: false, am: true }, { reliable: true })
    channel.emit('waymarkUpdate', ['1', '2', '3', '4', 'A', 'B', 'C', 'D'].map(n => ({ n, x: 0, z: 0, v: false })))
  })
  channel.on('ping', () => channel.emit('pong', { now: Date.now() }, { reliable: true }))
  channel.on('setPlayerData', data => console.log('setPlayerData', JSON.stringify(data)))
  channel.on('mapLoaded', data => {
    console.log('mapLoaded', JSON.stringify(data))
    channel.emit('partyPositions', { mt: -1, ot: -1, h1: -1, h2: -1, m1: -1, m2: -1, r1: -1, r2: -1 })
  })
  channel.onRaw(raw => {
    if (id === null) return
    console.log('raw', raw)
    io.raw.emit(raw)
  })
  channel.onDisconnect(() => console.log(`disconnected ${channel.id}`))
})

io.listen(port)
console.log(`fake xivsim on ${port}, password ${password}`)
