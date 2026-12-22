// The part of OpenCodeDotNet.Agents.AI that runs inside the OpenCode server. It asks the .NET application before a
// tool runs. It asks only for sessions that a run has registered, and for their subagents.
// Types are the only imports, so the file needs no build and no node_modules.
import type { Plugin } from "@opencode/plugin"

/**
 * A released change of this file needs a new version, also a fix: a copy that an application has installed in a project stays as it is.
 * The version is in every name, so copies of several versions work beside each other. Whoever raises it checks what a session that the old
 * version refuses after a crash does to a run with the new one: today the old copy goes on refusing.
 */
const VERSION = "1"
const ID = `opencode-agents-ai-bridge-${VERSION}`
/** `next` returns empty after this time, so that a connection which died without a word is noticed. */
const NEXT_MS = 20_000
/** Without an open `next` for this time, the application counts as gone. */
const GONE_MS = 10_000
const GONE = "The application that checks the tools of this session does not answer, so the call was refused. To go on, start the application again, or fork the session."
const WITHHELD = "The tool ran, but its result is withheld because the application did not answer."
type Data = Record<string, any>
type Hook = { readonly id: string; readonly name: string; readonly content: Data; readonly settle: (answer: Data) => void }
type Owner = {
  readonly id: string
  readonly session: string
  readonly hooks: ReadonlySet<string>
  /** Open until the answer has arrived, so a hook whose delivery got lost is offered again. In the order of their start. */
  readonly open: Map<string, Hook>
  readonly waiting: Set<() => void>
  /** An earlier run did not end in the regular way, so something of it can still work: a script, a command or a subagent. */
  readonly inherited: boolean
  timer?: ReturnType<typeof setTimeout>
  gone: boolean
}

/**
 * OpenCode loads a plugin once for each directory, and a session can move to another one. So the memory belongs to the server's
 * process: every copy of the bridge sees it, also after the plugin was loaded again.
 */
type Memory = {
  /** The last registration of each session. */
  readonly owners: Map<string, Owner>
  /** The parent of each session, or null. It never changes. */
  readonly parents: Map<string, string | null>
  next: number
}

const key = Symbol.for(ID)
const memory: Memory = ((globalThis as Data)[key as never] ??= { owners: new Map(), parents: new Map(), next: 0 })
const { owners, parents } = memory

/** What a script gets as the message of a failed call: OpenCode gives it the cause, and only the model the tool's own message. */
const cause = (error: any): string => (error?.error === undefined ? "" : cause(error.error)) || String(error?.message ?? error)

const data = { type: "object", additionalProperties: true } as const
const method = { input: data, output: data } as const

export default {
  id: ID,
  setup: async (host) => {
    const ownerOf = async (sessionID: string): Promise<Owner | undefined> => {
      for (let current: string | null = sessionID; current !== null && owners.size > 0; ) {
        const owner = owners.get(current)
        if (owner) return owner
        if (!parents.has(current)) parents.set(current, (await host.session.get({ sessionID: current as never })).parentID ?? null)
        current = parents.get(current) ?? null
      }
      return undefined
    }

    /**
     * Nobody answers any more, so every later call of the session and its subagents is refused: they can go on without the application.
     * Only the next run with hooks ends that, and only for as long as it lasts.
     */
    const lose = (owner: Owner) => {
      owner.gone = true
      clearTimeout(owner.timer)
      for (const hook of owner.open.values()) hook.settle({ refuse: GONE })
      owner.open.clear()
      for (const wake of owner.waiting) wake()
    }

    const watch = (owner: Owner) => {
      clearTimeout(owner.timer)
      owner.timer = setTimeout(() => lose(owner), GONE_MS)
    }

    /** The application's answer, or nothing when no application has this hook for the session. */
    const ask = async (name: string, sessionID: string, content: Data): Promise<Data | undefined> => {
      const owner = await ownerOf(sessionID)
      if (owner?.gone) return { refuse: GONE }
      if (!owner?.hooks.has(name)) return undefined
      return new Promise((settle) => {
        const id = String(++memory.next)
        // OpenCode refuses an answer with an undefined value inside.
        owner.open.set(id, { id, name, content: JSON.parse(JSON.stringify(content)), settle })
        for (const wake of owner.waiting) wake()
      })
    }

    const find = (id: string) => [...owners.values()].find((owner) => owner.id === id && !owner.gone)

    await host.rpc.register(
      { id: ID, methods: { hello: method, register: method, next: method, answer: method, unregister: method }, events: {} } as const,
      {
        hello: async () => ({}),
        register: async (input: Data) => {
          const former = owners.get(input.session)
          if (former) lose(former)
          const owner: Owner = { id: input.registration, session: input.session, hooks: new Set(input.hooks), open: new Map(), waiting: new Set(), inherited: former !== undefined, gone: false }
          owners.set(input.session, owner)
          watch(owner)
          return {}
        },
        next: async (input: Data, context) => {
          const owner = find(input.registration)
          if (!owner) return { lost: true }
          const fresh = () => [...owner.open.values()].find((hook) => !input.have.includes(hook.id))
          clearTimeout(owner.timer)
          if (!fresh())
            await new Promise<void>((resolve) => {
              const done = () => {
                clearTimeout(limit)
                owner.waiting.delete(done)
                resolve()
              }
              const limit = setTimeout(done, NEXT_MS)
              owner.waiting.add(done)
              context.signal.addEventListener("abort", done, { once: true })
            })
          if (owner.gone) return { lost: true }
          if (owner.waiting.size === 0) watch(owner)
          const hook = fresh()
          return hook ? { hook: { id: hook.id, name: hook.name, content: hook.content } } : {}
        },
        answer: async (input: Data) => {
          const owner = find(input.registration)
          const hook = owner?.open.get(input.hook)
          owner?.open.delete(input.hook)
          hook?.settle(input.answer)
          return {}
        },
        unregister: async (input: Data) => {
          // Also one that counted as gone, because its connection was lost for a while.
          const owner = [...owners.values()].find((owner) => owner.id === input.registration)
          if (!owner) return {}
          lose(owner)
          if (input.keep || owner.inherited) return {}
          owners.delete(owner.session)
          if (owners.size === 0) parents.clear()
          return {}
        },
      },
    )

    await host.tool.hook("execute.before", async (event) => {
      const { input, codemode, sessionID, agent, messageID, id } = event
      // The model can also call a tool by the name that it has in scripts, `opencode.session.move`.
      const tool = event.tool.replaceAll(".", "_")
      const answer = await ask("tool.execute.before", sessionID, { tool, input, codemode, sessionID, agent, messageID, id })
      if (!answer) return
      if (answer.refuse !== undefined) throw new Error(answer.refuse)
      event.tool = answer.tool
      event.input = answer.input
    })

    await host.tool.hook("execute.after", async (event) => {
      const { tool, input, codemode, sessionID, agent, messageID, id } = event
      const call = { tool, input, codemode, sessionID, agent, messageID, id }
      if (event.status === "completed") {
        const { content, output, metadata } = event.result
        const parts = typeof content === "string" ? [{ type: "text", text: content }] : (content ?? [])
        const answer = await ask("tool.execute.after", sessionID, { ...call, result: { content: parts, output, metadata } })
        if (answer?.refuse !== undefined) event.result = { content: [{ type: "text", text: answer.refuse === GONE ? WITHHELD : answer.refuse }] }
        else if (answer?.result) event.result = answer.result
      } else {
        const { metadata } = event.error
        const error = { message: codemode ? cause(event.error) : event.error.message, metadata }
        const answer = await ask("tool.execute.after", sessionID, { ...call, error })
        // A new error, because the old one has a cause that a script would get.
        if (answer?.refuse !== undefined) event.error = { message: answer.refuse === GONE ? WITHHELD : answer.refuse } as never
        else if (answer) event.error = (answer.error ?? error) as never
      }
    })

    await host.permission.hook("evaluate", async (event) => {
      const { sessionID, agent, action, resources, metadata, source, effect, message } = event
      const answer = await ask("permission.evaluate", sessionID, { sessionID, agent, action, resources, metadata, source, effect, message })
      if (!answer) return
      if (answer.refuse !== undefined) Object.assign(event, { effect: "deny", message: answer.refuse })
      // Without a message the application has removed it.
      else if (answer.effect) Object.assign(event, { effect: answer.effect, message: answer.message })
    })

    await host.session.hook("prompt", async (event) => {
      // A run with hooks asks for this skill, which does not exist. So OpenCode refuses its prompt where no bridge takes it out.
      // It is the one of the session's registration: a prompt that comes late, after its run has ended, must not run without the hooks.
      const owner = owners.get(event.sessionID)
      if (owner && !owner.gone) event.prompt.skills = event.prompt.skills?.filter((skill) => skill.id !== `${ID}-${owner.id}`)
    })
    // The registrations stay when OpenCode loads the bridge again. The application's next call goes to the new copy, or its time runs out.
  },
} satisfies Plugin
