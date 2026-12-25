// Measures how the Electron version takes the same texts that MarkText.Revive.Benchmarks uses.
//
//   MarkTextReviveBenchmarks.exe --corpus corpus          writes the texts
//   pnpm install && pnpm run build                        builds the Electron version, or use an installed one
//   node benchmarks/Original/measure.mjs --corpus corpus [--app <folder with its package.json>] [--executable <MarkText.exe>]
//        [--kinds text,table] [--sizes 10000,100000] [--timeout 60] [--output original.json]
import { createRequire } from 'node:module'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'

const options = {}
for (let i = 2; i < process.argv.length; i += 2) options[process.argv[i].slice(2)] = process.argv[i + 1]
const project = path.resolve(options.app ?? 'packages/desktop')
const { _electron } = createRequire(path.join(project, 'package.json'))('playwright')
const timeout = Number(options.timeout ?? 60) * 1000
const kinds = (options.kinds ?? 'text,chinese,mixed,markdown,table,list,code,math,line').split(',')
const sizes = (options.sizes ?? '10000,100000').split(',').map(Number)

const executable = () => {
  if (options.executable) return options.executable
  const electron = path.dirname(createRequire(path.join(project, 'package.json')).resolve('electron/package.json'))
  return path.join(electron, 'dist', fs.readFileSync(path.join(electron, 'path.txt'), 'utf8').trim())
}

const launch = async () => {
  const data = fs.mkdtempSync(path.join(os.tmpdir(), 'marktext-measure-'))
  const file = path.join(data, 'empty.md')
  fs.writeFileSync(file, '')
  const start = performance.now()
  const app = await _electron.launch({
    executablePath: executable(),
    args: [...(options.executable ? [] : [project]), ...(process.platform === 'linux' ? ['--no-sandbox'] : []), '--user-data-dir', data, file],
    cwd: options.executable ? undefined : project,
    timeout: 60000
  })
  const page = await app.firstWindow()
  await page.waitForSelector('.mu-editor, .mu-container, .ag-container', { timeout: 60000 })
  return { app, page, data, started: performance.now() - start }
}

const measure = async (kind, size) => {
  const text = fs.readFileSync(path.join(options.corpus, `${kind}-${size}.md`), 'utf8')
  const { app, page, data, started } = await launch()
  try {
    await page.waitForTimeout(1500)
    await app.evaluate(({ clipboard }, value) => clipboard.writeText(value), text)
    await page.click('.mu-editor, .mu-container, .ag-container')
    // A timer that should fire all the time shows how long the page did not react. It works like the meter of the
    // native benchmark: the paste is over when nothing has held it up for half a second.
    await page.evaluate(() => {
      const state = (window.__measure = { start: performance.now(), last: performance.now(), longest: 0, busyUntil: 0, visible: 0, frames: 0 })
      const channel = new MessageChannel()
      channel.port1.onmessage = () => {
        const now = performance.now()
        const gap = now - state.last
        if (gap > state.longest) state.longest = gap
        if (gap > 16) state.busyUntil = now
        state.last = now
        setTimeout(() => channel.port2.postMessage(0), 1)
      }
      channel.port2.postMessage(0)
      const empty = document.querySelector('.mu-container, .ag-container, .mu-editor').textContent.length
      const look = () => {
        if (!state.visible && document.querySelector('.mu-container, .ag-container, .mu-editor').textContent.length > empty + 100) {
          requestAnimationFrame(() => { state.visible ||= performance.now() })
          return
        }
        requestAnimationFrame(look)
      }
      requestAnimationFrame(look)
      document.addEventListener('paste', () => { state.start = performance.now() }, { capture: true, once: true })
    })
    const sent = performance.now()
    await app.evaluate(({ BrowserWindow }) => BrowserWindow.getAllWindows()[0].webContents.paste())
    let state
    for (;;) {
      if (performance.now() - sent > timeout) return { kind, size, started, timedOut: timeout }
      await new Promise((resolve) => setTimeout(resolve, 200))
      state = await Promise.race([
        page.evaluate(() => ({ ...window.__measure, now: performance.now() })),
        new Promise((resolve) => setTimeout(() => resolve(undefined), Math.max(0, timeout - (performance.now() - sent))))
      ])
      if (state?.visible && state.now - state.busyUntil > 500) break
    }
    const memory = await app.evaluate(({ app: electron }) => electron.getAppMetrics().reduce((sum, item) => sum + item.memory.workingSetSize, 0) / 1024)
    // What a key costs once the text is there.
    const keys = []
    for (let i = 0; i < 8; i++) {
      const key = await Promise.race([
        page.evaluate(() => new Promise((resolve) => {
          const start = performance.now()
          document.execCommand('insertText', false, 'x')
          requestAnimationFrame(() => setTimeout(() => resolve(performance.now() - start), 0))
        })),
        new Promise((resolve) => setTimeout(() => resolve(undefined), 20000))
      ])
      if (key === undefined) break
      keys.push(key)
      await page.waitForTimeout(150)
    }
    keys.sort((a, b) => a - b)
    return {
      kind, size, started, visible: state.visible - state.start, complete: Math.max(state.visible, state.busyUntil) - state.start, longest: state.longest,
      key: keys[keys.length >> 1], memory, blocks: await page.evaluate(() => document.querySelectorAll('.mu-container *, .ag-container *').length)
    }
  } finally {
    const child = app.process()
    await Promise.race([app.evaluate(({ app: electron }) => electron.exit(0)).catch(() => {}), new Promise((resolve) => setTimeout(resolve, 2000))])
    if (child.exitCode === null && child.signalCode === null) {
      const gone = new Promise((resolve) => child.once('exit', resolve))
      child.kill('SIGKILL')
      await gone
    }
    // Its helpers may still write files there. A folder that stays behind must not cost the result.
    try { fs.rmSync(data, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }) } catch { /* left to the system */ }
  }
}

const results = []
const show = (value) => (value === undefined ? '-' : Math.round(value))
console.log(`${os.platform()} ${os.release()}, ${os.cpus()[0]?.model}, ${os.cpus().length} threads`)
console.log('| Text | Characters | Visible (ms) | Everything done (ms) | Longest time without reaction (ms) | One key (ms) | Memory (MB) | Elements |\n|---|--:|--:|--:|--:|--:|--:|--:|')
for (const size of sizes) {
  for (const kind of kinds) {
    const result = await measure(kind, size).catch((error) => ({ kind, size, error: String(error).split('\n')[0] }))
    results.push(result)
    if (result.error) console.log(`| ${kind} | ${size} | ${result.error} |`)
    else if (result.timedOut) console.log(`| ${kind} | ${size} | not finished after ${result.timedOut / 1000} s |`)
    else console.log(`| ${kind} | ${size} | ${show(result.visible)} | ${show(result.complete)} | ${show(result.longest)} | ${show(result.key)} | ${show(result.memory)} | ${result.blocks} |`)
  }
}
if (options.output) fs.writeFileSync(options.output, JSON.stringify(results, null, 2))

// Connections to programs that were killed would keep this one running.
process.exit(0)
