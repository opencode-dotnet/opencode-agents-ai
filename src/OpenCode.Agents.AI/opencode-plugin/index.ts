// The part of OpenCodeDotNet.Agents.AI that runs inside the OpenCode server. It asks the .NET application before a
// tool runs and before a request goes to a model. It asks only for sessions that a run has registered, and for their subagents.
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
const GONE = "The application that has hooks in this session does not answer, so this was refused. To go on, start the application again, or fork the session."
const WITHHELD = "The tool ran, but its result is withheld because the application did not answer."
const REQUEST = "session.model.request"
/** The address of every provider that the bridge adds. Nothing answers there, so a session without the application reaches nobody. */
const NOWHERE = "http://127.0.0.1:9/opencode-agents-ai-bridge"
/** For a comparison: without the order of the fields, and without those that are not set. */
const plain = (value: unknown) =>
  JSON.stringify(value, (_, item) => (isData(item) ? Object.fromEntries(Object.entries(item).sort(([a], [b]) => (a < b ? -1 : 1))) : item))
type Data = Record<string, any>
/** What hooks are asked about. After a crash the session stays refused for exactly that. */
type Part = "tool" | "model"
const partOf = (hook: string): Part => (hook === REQUEST ? "model" : "tool")
type Hook = { readonly id: string; readonly name: string; readonly content: Data; readonly settle: (answer: Data) => void }
type Owner = {
  readonly id: string
  readonly session: string
  readonly hooks: ReadonlySet<string>
  /** The names of the application's providers. */
  readonly providers: ReadonlySet<string>
  /** Open until the answer has arrived, so a hook whose delivery got lost is offered again. In the order of their start. */
  readonly open: Map<string, Hook>
  readonly waiting: Set<() => void>
  /** An earlier run did not end in the regular way, so something of it can still work: a script, a command or a subagent. */
  readonly inherited: ReadonlySet<Part>
  /** What is refused once the application is gone. */
  left: ReadonlySet<Part>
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
  /** The providers of all applications, without address, key and headers. OpenCode has them only while a run uses them. */
  readonly providers: Map<string, Data>
  next: number
}

const key = Symbol.for(ID)
const memory: Memory = ((globalThis as Data)[key as never] ??= { owners: new Map(), parents: new Map(), providers: new Map(), next: 0 })
const { owners, parents, providers } = memory

/** What a script gets as the message of a failed call: OpenCode gives it the cause, and only the model the tool's own message. */
const cause = (error: any): string => (error?.error === undefined ? "" : cause(error.error)) || String(error?.message ?? error)

/** As OpenCode builds a model from its configuration, for the fields that the package lets through. */
const modelOf = (providerID: string, id: string, { modelID, name, family, compatibility, settings, body, variants, capabilities, cost, limit }: Data) => ({
  id,
  modelID: modelID ?? id,
  providerID,
  name: name ?? id,
  family,
  compatibility,
  settings,
  body,
  capabilities: { tools: true, input: ["text", "image"], output: ["text"], ...capabilities },
  variants: variants ?? [],
  time: { released: 0 },
  cost: (cost === undefined ? [] : [cost].flat()).map(({ tier, input, output, cache }: Data) => ({ tier, input, output, cache: { read: 0, write: 0, ...cache } })),
  status: "active",
  enabled: true,
  limit: { context: 200_000, output: 32_000, ...limit },
})

const isData = (value: unknown): value is Data => typeof value === "object" && value !== null && !Array.isArray(value)
/** As OpenCode puts the fields of a model over those of its provider. */
const merge = (base: Data | undefined, over: Data | undefined): Data | undefined =>
  base && over ? { ...base, ...Object.fromEntries(Object.entries(over).map(([key, value]) => [key, isData(base[key]) && isData(value) ? merge(base[key], value) : value])) } : (over ?? base)
/** The part of a model with which a key or another address could come in. */
const essence = ({ id, package: from, headers, body, settings, variants }: Data) => ({ id, package: from, headers, body, settings, variants })
const infoOf = (id: string) => {
  const { name, package: from, settings, body } = providers.get(id)! // Only a known provider is added.
  // Without an integration of its own, OpenCode would attach a login that has the provider's name. And without `apiKey: false`, some packages
  // take a key from the server's environment. Both would go to the application's address.
  return { id, name: name ?? id, activation: "enabled", integrationID: ID, package: from, body, settings: { ...settings, baseURL: NOWHERE, apiKey: false } }
}
const modelsOf = (id: string) => Object.entries(providers.get(id)!.models as Data).map(([model, config]) => modelOf(id, model, config)) // As above.
const byID = (a: Data, b: Data) => (a.id < b.id ? -1 : 1)
/** Whether these are the provider and the models that the bridge adds under this name, as OpenCode shows them. */
const isSame = (id: string, listed: readonly Data[] | undefined, all: readonly Data[] | undefined): boolean => {
  if (!listed || !all) return false
  const expected = infoOf(id)
  // OpenCode shows a model with what it takes from its provider.
  const own = modelsOf(id)
    .sort(byID)
    .map((model) => ({ ...essence(model), package: expected.package, settings: merge(expected.settings, model.settings), body: merge(expected.body, model.body) }))
  const models = all.filter((model) => model.providerID === id).sort(byID)
  return plain(listed.find((provider) => provider.id === id)) === plain(expected) && plain(models.map(essence)) === plain(own)
}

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
      owner.left = new Set([...owner.inherited, ...[...owner.hooks].map(partOf)])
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
      const part = partOf(name)
      const refused = owner?.gone ? owner.left.has(part) : owner?.inherited.has(part) && ![...owner.hooks].some((hook) => partOf(hook) === part)
      if (refused) return { refuse: GONE }
      if (owner?.gone || !owner?.hooks.has(name)) return undefined
      return new Promise((settle) => {
        const id = String(++memory.next)
        // OpenCode refuses an answer with an undefined value inside.
        owner.open.set(id, { id, name, content: JSON.parse(JSON.stringify(content)), settle })
        for (const wake of owner.waiting) wake()
      })
    }

    /** The providers that this copy has added in its directory, as they were then. */
    const added = new Map<string, Data>()
    let stale = false
    let placing: Promise<void> = Promise.resolve()
    /** Counts how often OpenCode has built its providers and models. What was compared once stays true until it builds them again. */
    let builds = 0
    const compared = new Map<string, { readonly build: number; readonly own: boolean }>()
    // Registered before OpenCode adds its configuration, so its policy, which comes last, holds for these providers too.
    await host.provider.transform((editor) => {
      builds++
      for (const id of added.keys()) if (!editor.get(id)) editor.add({ info: infoOf(id) as never, models: modelsOf(id) as never })
    })
    await host.model.transform(() => {
      builds++
    })

    /** An error that says anything else than "not found" does not make the name free. */
    const exists = (id: string) => host.provider.get({ providerID: id }).then(() => true, (error) => !String(error?.message ?? error).includes("not found"))
    /**
     * Whether OpenCode has exactly the provider that the bridge has added. An entry of the same name that comes into the configuration
     * later changes it, for example by a key, and that key would go to the application's address.
     */
    const isOwn = async (id: string): Promise<boolean> => {
      while (added.has(id)) {
        const build = builds
        const known = compared.get(id)
        if (known?.build === build) return known.own
        // OpenCode cannot show every changed provider to a plugin. One that nobody can read is not the bridge's either.
        const [listed, all] = await Promise.all([host.provider.list(), host.model.list()]).catch(() => [])
        if (build !== builds) continue
        compared.set(id, { build, own: isSame(id, listed?.data, all?.data) })
      }
      return false
    }

    /**
     * Adds the providers of a run in this directory, and takes away those of runs that have ended. It is called in hooks that OpenCode
     * calls only when the configuration is loaded, so it sees the configured providers before it adds one of the same name.
     */
    const place = (owner?: Owner) =>
      (placing = placing
        .catch(() => {})
        .then(async () => {
          const used = new Set([...owners.values()].flatMap((owner) => (owner.gone ? [] : [...owner.providers])))
          const names = new Set([...added.keys(), ...(owner?.providers ?? [])])
          if (names.size === 0 && !stale) return
          // OpenCode's own plugins add the server's login to the requests of a provider by its name, also when the provider is not there yet.
          const logins = new Set((await host.integration.list()).data.map((integration) => integration.id as string))
          for (const id of names) {
            // One that is gone after it was added is forbidden by the server's policy. It stays, so that the policy decides again.
            const updated = added.has(id) && added.get(id) !== providers.get(id)
            const free = used.has(id) && !logins.has(id) && (updated || !(await exists(id)) || (await isOwn(id)))
            if (free === added.has(id) && !updated) continue
            if (free) added.set(id, providers.get(id)!) // It is one of the keys.
            else added.delete(id)
            stale = true
          }
          if (stale) await host.provider.reload()
          stale = false
        }))

    const find = (id: string) => [...owners.values()].find((owner) => owner.id === id && !owner.gone)

    await host.rpc.register(
      { id: ID, methods: { hello: method, register: method, next: method, answer: method, unregister: method }, events: {} } as const,
      {
        hello: async () => {
          const taken: string[] = []
          const forbidden: string[] = []
          for (const id of providers.keys())
            if (!(await isOwn(id))) (added.has(id) && !(await exists(id)) ? forbidden : taken).push(id)
          return { taken, forbidden }
        },
        register: async (input: Data) => {
          const added: Data = input.providers ?? {}
          for (const [id, provider] of Object.entries(added)) {
            const same = JSON.stringify(providers.get(id)) === JSON.stringify(provider)
            if (!same && [...owners.values()].some((owner) => !owner.gone && owner.session !== input.session && owner.providers.has(id))) return { different: id }
          }
          for (const [id, provider] of Object.entries(added)) {
            if (JSON.stringify(providers.get(id)) === JSON.stringify(provider)) continue
            providers.set(id, provider)
          }
          const former = owners.get(input.session)
          if (former && !former.gone) lose(former)
          const inherited = former?.left ?? new Set<Part>()
          const owner: Owner = { id: input.registration, session: input.session, hooks: new Set(input.hooks), providers: new Set(Object.keys(added)), open: new Map(), waiting: new Set(), inherited, left: inherited, gone: false }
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
          if (!input.keep) {
            owner.left = owner.inherited
            if (owner.left.size === 0) owners.delete(owner.session)
            if (owners.size === 0) parents.clear()
          }
          // The end of the run does not depend on it.
          await place().catch(() => {})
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

    await host.session.hook("model.request", async (event) => {
      const { sessionID, agent, model, kind, baseURL, headers } = event
      const own = baseURL === NOWHERE && (await isOwn(model.providerID))
      const answer = await ask(REQUEST, sessionID, { sessionID, agent, model, kind, headers, own, baseURL: own ? undefined : baseURL })
      if (!answer) return
      if (answer.refuse !== undefined) throw new Error(answer.refuse)
      event.baseURL = answer.baseURL
      event.headers = answer.headers
    })

    await host.session.hook("prompt", async (event) => {
      // A run with hooks asks for this skill, which does not exist. So OpenCode refuses its prompt where no bridge takes it out.
      // It is the one of the session's registration: a prompt that comes late, after its run has ended, must not run without the hooks.
      // It also stays when the application's provider cannot be used here.
      const owner = owners.get(event.sessionID)
      if (!owner || owner.gone) return
      await place(owner)
      for (const id of owner.providers) if (!(await isOwn(id))) return
      event.prompt.skills = event.prompt.skills?.filter((skill) => skill.id !== `${ID}-${owner.id}`)
    })
    // The session can have moved here, and OpenCode looks up the model after this hook. The sessions of others do not depend on this.
    await host.session.hook("experimental.step", async (event) => {
      const owner = await ownerOf(event.sessionID)
      if (owner && !owner.gone) await place(owner)
    })

    // The registrations stay when OpenCode loads the bridge again. The application's next call goes to the new copy, or its time runs out.
  },
} satisfies Plugin
