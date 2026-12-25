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
const GONE = "The application that has hooks in this session does not answer, so this was refused. To go on, start the application again. When that does not help, fork the session or restart OpenCode."
const WITHHELD = "The tool ran, but its result is withheld because the application did not answer."
/** OpenCode asks about a refused call, too, so the model must not read that the tool ran. */
const FAILED = "The tool failed, and its error is withheld because the application did not answer."
const FOREIGN = "This belongs to the run of another session."
const REQUEST = "session.model.request"
const PROMPT = "session.prompt"
const CONTEXT = "session.context"
const RETRY = "session.retry"
const IDLE = "session.idle"
const STEP = "session.step"
/** Stands for an image or another file in what the application gets of a request. OpenCode has an object with methods there, so that stays here. */
const ASSET = `${ID}-asset`
/** The address of every provider that the bridge adds. Nothing answers there, so a session without the application reaches nobody. */
const NOWHERE = "http://127.0.0.1:9/opencode-agents-ai-bridge"
/** For a comparison: without the order of the fields, and without those that are not set. */
const plain = (value: unknown) =>
  JSON.stringify(value, (_, item) => (isData(item) ? Object.fromEntries(Object.entries(item).sort(([a], [b]) => (a < b ? -1 : 1))) : item))
type Data = Record<string, any>
/** What an application adds for its session. */
const KINDS = ["provider", "agent", "skill", "mcp"] as const
type Kind = (typeof KINDS)[number]
const each = <T>(make: () => T): Record<Kind, T> => ({ provider: make(), agent: make(), skill: make(), mcp: make() })
/** What hooks are asked about. After a crash the session stays refused for exactly that. A hook that only says how OpenCode goes on refuses nothing. */
type Part = "tool" | "model" | "prompt"
const partOf = (hook: string): Part | undefined => ([REQUEST, CONTEXT].includes(hook) ? "model" : hook === PROMPT ? "prompt" : [RETRY, IDLE, STEP].includes(hook) ? undefined : "tool")
type Hook = { readonly id: string; readonly name: string; readonly content: Data; readonly settle: (answer: Data) => void }
type Owner = {
  readonly id: string
  readonly session: string
  readonly hooks: ReadonlySet<string>
  /** What the application adds, by its name; a provider is without address, key and headers. OpenCode has it only while the run lasts. */
  readonly adds: Readonly<Record<Kind, ReadonlyMap<string, Data>>>
  /** Open until the answer has arrived, so a hook whose delivery got lost is offered again. In the order of their start. */
  readonly open: Map<string, Hook>
  readonly waiting: Set<() => void>
  /** An earlier run did not end in the regular way, so something of it can still work: a script, a command or a subagent. */
  readonly inherited: ReadonlySet<Part>
  /** What is refused once the application is gone. */
  left: ReadonlySet<Part>
  timer?: ReturnType<typeof setTimeout>
  gone: boolean
  /** Where something was added for it: a session can move while its run lasts. */
  readonly places: Set<Place>
}
/** `place` is the one of the newest copy: OpenCode does not stop what an older one is doing. */
type Place = { readonly added: Added; place: (owner?: Owner) => Promise<void> }

/**
 * OpenCode loads a plugin once for each directory, and a session can move to another one. So the memory belongs to the server's
 * process: every copy of the bridge sees it, also after the plugin was loaded again.
 */
type Memory = {
  /** The last registration of each session. */
  readonly owners: Map<string, Owner>
  /** The parent of each session, or null. It never changes. */
  readonly parents: Map<string, string | null>
  /** What is added in each directory. It outlives a copy, so the next one has it when OpenCode loads the plugins again during a run. */
  readonly directories: Map<string, Place>
  /** OpenCode gives a provider the login that is stored under this ID. Nobody can store one before, because it is new in each process. */
  readonly integration: string
  next: number
}
/** What the bridge has added in a directory, and for which runs. */
type Added = Readonly<Record<Kind, Map<string, { readonly content: Data; readonly owners: ReadonlySet<Owner> }>>>

/** The skill that a run asks for, see `session.prompt`. A real skill can have a name that only begins like it. */
const PROOF = new RegExp(`^${ID}-[0-9a-f]{32}$`)

const key = Symbol.for(ID)
const memory: Memory = ((globalThis as Data)[key as never] ??= { owners: new Map(), parents: new Map(), directories: new Map(), integration: `${ID}-${crypto.randomUUID()}`, next: 0 })
const { owners, parents, integration } = memory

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
const infoOf = (id: string, { name, package: from, settings, body }: Data) => ({
  id,
  name: name ?? id,
  activation: "enabled",
  // Without an integration of its own, OpenCode would attach a login that has the provider's name. And without `apiKey: false`, some packages
  // take a key from the server's environment. Both would go to the application's address.
  integrationID: integration,
  package: from,
  body,
  settings: { ...settings, baseURL: NOWHERE, apiKey: false },
})
const modelsOf = (id: string, { models }: Data) => Object.entries(models as Data).map(([model, config]) => modelOf(id, model, config))
const byID = (a: Data, b: Data) => (a.id < b.id ? -1 : 1)
/** Whether these are the provider and the models that the bridge adds under this name, as OpenCode shows them. */
const isSame = (id: string, provider: Data, listed: readonly Data[] | undefined, all: readonly Data[] | undefined): boolean => {
  if (!listed || !all) return false
  const expected = infoOf(id, provider)
  // OpenCode shows a model with what it takes from its provider.
  const own = modelsOf(id, provider)
    .sort(byID)
    .map((model) => ({ ...essence(model), package: expected.package, settings: merge(expected.settings, model.settings), body: merge(expected.body, model.body) }))
  const models = all.filter((model) => model.providerID === id).sort(byID)
  return plain(listed.find((item) => item.id === id)) === plain(expected) && plain(models.map(essence)) === plain(own)
}

/**
 * The front matter and the body of a skill's file, as OpenCode reads them. Other coding agents allow a colon or a "[tag]" in a value without
 * quotes, so OpenCode takes such a line as a text, too. It skips a file that it cannot read; an application gets to know why.
 */
const skillOf = async (id: string, { path, text }: Data): Promise<Data> => {
  const [, front, content] = /^---\r?\n([\s\S]*?)\r?\n---[^\S\n]*\n?([\s\S]*)$/.exec(text) ?? ["", "", text]
  const yaml = (globalThis as Data).Bun?.YAML
  const isValid = (line: string) => {
    try {
      return yaml.parse(line) !== undefined
    } catch {
      return false
    }
  }
  if (!yaml) throw new Error("this build of OpenCode has no reader for the front matter of a skill")
  let fields: Data
  try {
    fields = yaml.parse(front) ?? {}
  } catch {
    fields = yaml.parse(front.replace(/^(\w+)\s*:[^\S\n]+(?!["'])(.+)$/gm, (line: string, name: string, value: string) => (isValid(line) || /^[[{][^\]}]*$/.test(value) ? line : `${name}: ${JSON.stringify(value.trim())}`))) ?? {}
  }
  if (!isData(fields)) throw new Error("its front matter has no fields")
  for (const name of ["name", "description"]) if (fields[name] !== undefined && typeof fields[name] !== "string") throw new Error(`its '${name}' is no text`)
  const isTrue = (value: unknown) => (["true", "yes", "on", "1"].includes(String(value).trim().toLowerCase()) ? true : ["false", "no", "off", "0"].includes(String(value).trim().toLowerCase()) ? false : undefined)
  const autoinvoke = isTrue(fields.metadata?.["opencode/autoinvoke"]) ?? (isTrue(fields["disable-model-invocation"]) ? false : undefined)
  // The files beside the skill are there only when the server has the application's disk.
  const { readFile } = await import("node:fs/promises")
  const here = await readFile(path, "utf8").then((found: string) => found.replace(/^\uFEFF/, "") === text, () => false)
  const skill = { id, name: fields.name ?? id, description: fields.description, autoinvoke, path: here ? path : `skill://${id}/SKILL.md`, content }
  // OpenCode takes no field without a value.
  return JSON.parse(JSON.stringify(skill))
}
/** An ID is a pattern in OpenCode's rules, and on Windows a pattern ignores upper and lower case. The same IDs are free on every system. */
const isSameID = (a: string, b: string) => a.replaceAll("\\", "/").toLowerCase() === b.replaceAll("\\", "/").toLowerCase()
/** How OpenCode begins the names of the tools of an MCP server. On Windows its rules ignore upper and lower case. */
const prefixOf = (server: string) => `${server.replace(/[^a-zA-Z0-9_-]/g, "_").toLowerCase()}_`
/** Why a run cannot go on. */
const LATER: Record<string, string> = {
  taken: "because somebody added one with the same ID.",
  forbidden: "because the policy of the server forbids it.",
  different: "because another run uses the ID with another content.",
}
/** The connection that offers the functions of a session. The package makes the same name of the session's ID. */
const connectionOf = (sessionID: string) => {
  let hash = 14695981039346656037n
  for (let i = 0; i < sessionID.length; i++) hash = ((hash ^ BigInt(sessionID.charCodeAt(i))) * 1099511628211n) & 0xffffffffffffffffn
  return `app_${(hash >> 24n).toString(16).padStart(10, "0")}`
}
const reasonOf = (error: any) => String(error?.message ?? error)
const HEADING = "Available subagents:"

const data = { type: "object", additionalProperties: true } as const
const method = { input: data, output: data } as const

export default {
  id: ID,
  setup: async (host) => {
    /** A session and the sessions above it. */
    async function* lineOf(sessionID: string): AsyncGenerator<string> {
      for (let current: string | null = sessionID; current !== null; current = parents.get(current) ?? null) {
        yield current
        if (parents.has(current)) continue
        const session = await host.session.get({ sessionID: current as never }).catch((error) => {
          // When OpenCode ends while it deletes a session, those below it stay. Any other error must not pass over a hook.
          if (current === sessionID || error?._tag !== "SessionNotFoundError") throw error
        })
        if (session) parents.set(current, session.parentID ?? null)
      }
    }
    /** Their registrations, the nearest first. */
    async function* ownersOf(sessionID: string): AsyncGenerator<Owner> {
      if (owners.size === 0) return
      for await (const current of lineOf(sessionID)) if (owners.has(current)) yield owners.get(current)!
    }
    /** Those whose application is there. */
    const liveOf = async (sessionID: string): Promise<readonly Owner[]> => {
      const live: Owner[] = []
      for await (const owner of ownersOf(sessionID)) if (!owner.gone) live.push(owner)
      return live
    }

    /**
     * Nobody answers any more, so every later call of the session and its subagents is refused: they can go on without the application.
     * Only the next run with hooks ends that, and only for as long as it lasts.
     */
    const lose = (owner: Owner) => {
      owner.gone = true
      owner.left = new Set([...owner.inherited, ...[...owner.hooks].flatMap((hook) => partOf(hook) ?? [])])
      clearTimeout(owner.timer)
      for (const hook of owner.open.values()) hook.settle({ refuse: GONE })
      owner.open.clear()
      for (const wake of owner.waiting) wake()
    }

    /** Takes away what a lost run has added, in every directory. Nothing depends on it, and the next run in a directory does it, too. */
    const clear = (owner: Owner) => Promise.all([...new Set([here, ...owner.places])].map((directory) => directory.place().catch(() => {})))
    const watch = (owner: Owner) => {
      clearTimeout(owner.timer)
      owner.timer = setTimeout(() => {
        lose(owner)
        void clear(owner)
      }, GONE_MS)
    }

    /**
     * The answer of the nearest application that has this hook, or nothing when none has it. A registration without the hook does not hide the
     * one of a session above, but what one of them refuses after a crash is refused.
     */
    const ask = async (name: string, sessionID: string, content: Data | ((owner: Owner) => Data | string)): Promise<Data | undefined> => {
      const part = partOf(name)
      for await (const owner of ownersOf(sessionID)) {
        const refused = part && (owner.gone ? owner.left.has(part) : owner.inherited.has(part) && ![...owner.hooks].some((hook) => partOf(hook) === part))
        if (refused) return { refuse: GONE }
        if (owner.gone || !owner.hooks.has(name)) continue
        return new Promise((settle) => {
          const id = String(++memory.next)
          const sent = typeof content === "function" ? content(owner) : content
          // OpenCode refuses an answer with an undefined value inside.
          owner.open.set(id, { id, name, content: JSON.parse(typeof sent === "string" ? sent : JSON.stringify(sent)), settle })
          for (const wake of owner.waiting) wake()
        })
      }
      return undefined
    }

    const directory = JSON.stringify([host.location.directory, host.location.workspaceID])
    const here = memory.directories.get(directory) ?? { added: each(() => new Map()) as Added, place: async () => {} }
    memory.directories.set(directory, here)
    const { added } = here
    const stale = new Set<Kind>()
    let last = false
    /** What the rules deny because of an MCP server. It stays until the server has ended, so that nobody else sees a tool of it. */
    const hidden = new Map<string, Data>()
    /** Whether OpenCode takes the configuration of each MCP server that the bridge has set. One that is not here has another configuration. */
    const accepted = new Map<string, boolean>()
    /** OpenCode shows the tools of a server for a moment after its end. */
    const prefixes = new Set([...added.mcp.keys()].map(prefixOf))
    let placing: Promise<void> = Promise.resolve()
    /** Counts how often OpenCode has built its providers and models. What was compared once stays true until it builds them again. */
    let builds = 0
    const compared = new Map<string, { readonly build: number; readonly own: boolean }>()
    // Registered before OpenCode adds its configuration, so its policy, which comes last, holds for these providers too.
    await host.provider.transform((editor) => {
      builds++
      for (const [id, { content }] of added.provider) if (!editor.get(id)) editor.add({ info: infoOf(id, content) as never, models: modelsOf(id, content) as never })
    })
    await host.model.transform(() => {
      builds++
    })
    await host.skill.transform((editor) => {
      if (last) for (const [id, { content }] of added.skill) if (!editor.get(id)) editor.add(content as never)
    })
    await host.mcp.transform((editor) => {
      accepted.clear()
      for (const [id, { content }] of last ? added.mcp : [])
        if (!editor.get(id)) {
          try {
            editor.set(id, structuredClone(content.config))
            accepted.set(id, true)
          } catch {
            // Not the error's text: it can repeat a key.
            accepted.set(id, false)
          }
        }
    })
    // The user's own rules for all agents, which the configuration adds, hold for the application's agents too.
    await host.agent.transform((editor) => {
      for (const [id, { content }] of added.agent)
        if (!editor.get(id))
          editor.update(id, (agent) => {
            const { body, permissions, ...fields } = content
            Object.assign(agent, fields)
            Object.assign(agent.request.body, body)
            // The run's session goes on when the plugins were loaded again. Until the rules are back, nobody else sees the agent, and no model can start it.
            if (!last) Object.assign(agent, { hidden: true, mode: "primary" })
          })
    })
    /** What the bridge has added for single sessions, with the rules that somebody needs to use it. */
    const owned = (): readonly { readonly kind: Kind; readonly id: string; readonly rules: Data }[] => [
      ...[...added.skill.keys()].map((id) => ({ kind: "skill" as const, id, rules: { skill: id } })),
      ...[...added.agent.keys()].map((id) => ({ kind: "agent" as const, id, rules: { subagent: id } })),
      ...[...hidden].map(([id, rules]) => ({ kind: "mcp" as const, id, rules })),
    ]
    /** This one comes after the configuration, so it is registered with the first agent or skill, and not when the plugin is loaded. */
    const placeLast = async () => {
      if (last) return
      last = true
      await host.agent.transform((editor) => {
        for (const [id, { content }] of added.agent) {
          const agent = structuredClone(editor.get(id))
          if (!agent) continue
          // At the end of the list, an agent does not become the one with which other people's new sessions start.
          editor.remove(id)
          editor.update(id, (item) => {
            Object.assign(item, agent)
            item.permissions.push(...(content.permissions ?? []))
          })
        }
        // Only a session with a rule of its own can use them: the one of the run.
        const rules = owned().flatMap(({ rules }) => Object.entries(rules).map(([action, resource]) => ({ action, resource, effect: "deny" })))
        for (const { id } of editor.list()) editor.update(id, (agent) => void agent.permissions.push(...(rules as never[])))
      }).catch((error) => {
        last = false
        throw error
      })
      stale.add("skill").add("mcp")
    }

    const listed = async (kind: "agent" | "skill" | "mcp", id: string) => ((await host[kind].list()).data as readonly Data[]).filter((item) => isSameID(item.id ?? item.name, id))
    /** An error that says anything else than "not found" does not make the ID free. */
    const exists = async (kind: Kind, id: string) =>
      kind === "provider" ? host.provider.get({ providerID: id }).then(() => true, (error) => !reasonOf(error).includes("not found")) : (await listed(kind, id)).length > 0
    /**
     * Whether OpenCode has exactly the provider that the bridge has added. An entry of the same name that comes into the configuration
     * later changes it, for example by a key, and that key would go to the application's address.
     */
    const isOwn = async (id: string): Promise<boolean> => {
      for (let entry = added.provider.get(id); entry; entry = added.provider.get(id)) {
        const build = builds
        const before = compared.get(id)
        if (before?.build === build) return before.own
        // OpenCode cannot show every changed provider to a plugin. One that nobody can read is not the bridge's either.
        const [listed, all] = await Promise.all([host.provider.list(), host.model.list()]).catch(() => [])
        if (build !== builds) continue
        compared.set(id, { build, own: isSame(id, entry.content, listed?.data, all?.data) })
      }
      return false
    }

    /** Whether OpenCode has what the bridge has added, and not an entry of the same ID that came into the configuration later. */
    const isThere = async (kind: Kind, id: string): Promise<boolean> => {
      if (kind === "provider") return isOwn(id)
      if (kind === "mcp") return accepted.get(id) === true && (await listed(kind, id)).length === 1
      const { body = {}, permissions, ...content } = added[kind].get(id)?.content ?? {}
      const [{ permissions: _, ...found } = {} as Data, other] = await listed(kind, id)
      return !other && plain(found) === plain(kind === "skill" ? content : { id, name: id, mode: "primary", hidden: false, ...content, request: { settings: {}, headers: {}, body } })
    }
    /**
     * The rule for the tools of `shop` is `shop_*`. This finds another server, or a tool, that the rule would take from everybody else. It
     * also finds the server of another run whose rule would give that run the tools of this one.
     */
    const clashOf = async (owner: Owner, id: string): Promise<string | undefined> => {
      const own = prefixOf(id)
      const others = (await host.mcp.list()).data.map((server) => server.name as string).filter((name) => name !== id && !owner.adds.mcp.has(name))
      const isEnded = (prefix: string) => prefixes.has(prefix) && !others.some((name) => prefixOf(name) === prefix)
      const server = others.find((name) => prefixOf(name).startsWith(own) || (added.mcp.has(name) && own.startsWith(prefixOf(name))))
      return server ?? (await host.tool.list()).find((tool) => tool.id.toLowerCase().startsWith(own) && !isEnded(prefixOf(tool.options?.namespace ?? "")))?.id
    }
    /** Whether it is there for one of these runs. What a run has asked for is not enough: after a crash, somebody else can have added the same ID. */
    const isFor = (runs: readonly Owner[], kind: Kind, id: string) => runs.some((owner) => added[kind].get(id)?.owners.has(owner))
    /**
     * Whether an action uses something that the run of another session has added. The rules that allow it stay in the session of an earlier run, and a
     * fork has them too. They must not open what somebody else adds with the same ID, also not for a step of the run that is under way.
     */
    const isForeign = async (sessionID: string, action: string, resources: readonly string[]) => {
      const fits = (pattern: string, text: string) => (pattern.endsWith("*") ? text.toLowerCase().startsWith(pattern.slice(0, -1).toLowerCase()) : text === pattern)
      const used = owned().filter(({ rules }) => Object.entries(rules).some(([name, resource]) => fits(name, action) && resources.some((item) => fits(resource, item))))
      const runs = used.length > 0 ? await liveOf(sessionID) : []
      for (const { kind, id } of used) if (!isFor(runs, kind, id) || !(await isThere(kind, id))) return true
      return false
    }
    /** Why a run cannot use here what it adds, or nothing. */
    const problemOf = async (owner: Owner, kind: Kind, id: string) => {
      const entry = added[kind].get(id)
      if (!entry) {
        const other = kind === "mcp" && !(await exists(kind, id)) ? await clashOf(owner, id) : undefined
        return other ? `the rules for its tools would also hold for '${other}'. Give your server another name.` : "taken"
      }
      if (!entry.owners.has(owner)) return "different"
      if (await isThere(kind, id)) return undefined
      return (await exists(kind, id)) ? "taken" : kind === "mcp" && accepted.get(id) === false ? "its configuration is not valid." : "forbidden"
    }
    const problemsOf = async (owner: Owner | undefined) => {
      const problems: { readonly kind: Kind; readonly id: string; readonly reason: string }[] = []
      for (const kind of KINDS)
        for (const id of owner?.adds[kind].keys() ?? []) {
          const reason = await problemOf(owner!, kind, id) // Without an owner there is no ID.
          if (reason) problems.push({ kind, id, reason })
        }
      return problems
    }

    /**
     * Adds what a run needs in this directory, and takes away what belongs to runs that have ended. It is called in hooks that OpenCode calls
     * only when the configuration is loaded, so it sees what is configured before it adds something of the same name.
     */
    const place = (owner?: Owner): Promise<void> =>
      (placing = placing
        .catch(() => {})
        .then(async () => {
          if (owner && owner.adds.agent.size + owner.adds.skill.size + owner.adds.mcp.size > 0) await placeLast()
          const changes: (() => void)[] = []
          for (const kind of KINDS) {
            const names = new Set([...added[kind].keys(), ...(owner?.adds[kind].keys() ?? [])])
            if (names.size === 0) continue
            // OpenCode's own plugins add the server's login to the requests of a provider by its name, also when the provider is not there yet.
            const logins = new Set(kind === "provider" ? (await host.integration.list()).data.map((integration) => integration.id as string) : [])
            for (const id of names) {
              const entry = added[kind].get(id)
              const others = [...(entry?.owners ?? [])].filter((other) => !other.gone && other !== owner)
              const content = owner?.adds[kind].get(id)
              const updated = entry && content && plain(entry.content) !== plain(content)
              // The directory has one list, so the first run keeps the name.
              if (updated && others.length > 0) continue
              const users = content && owner ? [...others, owner] : others
              // One that is gone after it was added is forbidden by the server's policy. It stays, so that the policy decides again.
              const clash = kind === "mcp" && content && owner && (await clashOf(owner, id))
              const free = users.length > 0 && !logins.has(id) && !clash && (updated || !(await exists(kind, id)) || (entry !== undefined && (await isThere(kind, id))))
              if (free) changes.push(() => added[kind].set(id, { content: content ?? entry!.content, owners: new Set(users) })) // Without content there is an entry.
              else changes.push(() => added[kind].delete(id))
              if (free === (entry !== undefined) && !updated) continue
              stale.add(kind)
              // The rules for the skills are in the agents.
              if (kind === "skill") stale.add("agent")
            }
          }
          if (here.place !== place) return
          // At once, so that nobody sees a skill or an agent without the rule that denies it.
          for (const change of changes) change()
          for (const [id, { content }] of added.mcp) {
            if (hidden.has(id)) continue
            hidden.set(id, content.rules)
            prefixes.add(prefixOf(id))
            stale.add("agent")
          }
          const reload = (kinds: readonly Kind[]) => Promise.all(kinds.filter((kind) => stale.has(kind)).map((kind) => host[kind].reload().then(() => stale.delete(kind))))
          await reload(["provider", "agent", "skill"])
          // A server begins after its rules and ends before them.
          await reload(["mcp"])
          for (const id of hidden.keys()) if (!added.mcp.has(id) && hidden.delete(id)) stale.add("agent")
          await reload(["agent"])
        }))
    here.place = place
    /** The run's end finds this directory also when it comes while something is still being added. */
    const placeFor = (owner: Owner) => {
      owner.places.add(here)
      return place(owner)
    }

    const running = (id: string) => [...owners.values()].find((owner) => owner.id === id && !owner.gone)

    await host.rpc.register(
      { id: ID, methods: { hello: method, register: method, next: method, answer: method, unregister: method }, events: {} } as const,
      {
        hello: async (input: Data) => {
          return { problems: await problemsOf(running(input.registration)) }
        },
        register: async (input: Data) => {
          const { providers = {}, agents = {}, skills = {}, mcpServers = {} } = input.additions ?? {}
          const skill = new Map<string, Data>()
          for (const [id, file] of Object.entries(skills as Data)) {
            try {
              skill.set(id, await skillOf(id, file))
            } catch (error) {
              return { problem: { kind: "skill", id, reason: reasonOf(error) } }
            }
          }
          const former = owners.get(input.session)
          if (former && !former.gone) lose(former)
          const inherited = former?.left ?? new Set<Part>()
          const adds = { provider: new Map<string, Data>(Object.entries(providers)), agent: new Map<string, Data>(Object.entries(agents)), skill, mcp: new Map<string, Data>(Object.entries(mcpServers)) }
          const owner: Owner = { id: input.registration, session: input.session, hooks: new Set(input.hooks), adds, open: new Map(), waiting: new Set(), inherited, left: inherited, gone: false, places: new Set(former?.places) }
          owners.set(input.session, owner)
          watch(owner)
          return {}
        },
        next: async (input: Data, context) => {
          const owner = running(input.registration)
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
          const owner = running(input.registration)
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
          await clear(owner)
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
      const name = tool.replaceAll(".", "_")
      // A person can have allowed it before the application's server was there, and OpenCode does not ask again.
      const isRead = event.status === "completed" && ["opencode_read_mcp_resource", "opencode_list_mcp_events"].includes(name)
      if (isRead && (await isForeign(sessionID, name, [`${(input as Data).server}:`, (input as Data).server]))) event.result = { content: FOREIGN }
      // OpenCode checks a list of all resources as one, so a rule against a server would refuse everybody else the whole list.
      if (event.status === "completed" && hidden.size > 0 && name === "opencode_list_mcp_resources") {
        const runs = await liveOf(sessionID)
        const { resources, templates } = (event.result.output ?? {}) as Data
        const isSeen = ({ server }: Data) => !hidden.has(server) || isFor(runs, "mcp", server)
        // Another plugin can have put a tool of its own there.
        if (resources && templates) event.result = { output: { resources: resources.filter(isSeen), templates: templates.filter(isSeen) }, metadata: event.result.metadata }
      }
      const call = { tool, input, codemode, sessionID, agent, messageID, id }
      if (event.status === "completed") {
        const { content, output, metadata } = event.result
        // Without content, OpenCode makes the model's text of the output.
        const text = typeof content === "string" ? content : typeof output === "string" ? output : (JSON.stringify(output) ?? "")
        const parts = typeof content !== "string" && content?.length ? content : [{ type: "text", text }]
        const answer = await ask("tool.execute.after", sessionID, { ...call, result: { content: parts, output, metadata } })
        if (answer?.refuse !== undefined) event.result = { content: [{ type: "text", text: answer.refuse === GONE ? WITHHELD : answer.refuse }] }
        else if (answer?.result) event.result = { ...answer.result, content: answer.result.content?.length ? answer.result.content : "" }
      } else {
        const { metadata } = event.error
        const error = { message: codemode ? cause(event.error) : event.error.message, metadata }
        const answer = await ask("tool.execute.after", sessionID, { ...call, error })
        // A new error, because the old one has a cause that a script would get.
        if (answer?.refuse !== undefined) event.error = { message: answer.refuse === GONE ? FAILED : answer.refuse } as never
        else if (answer) event.error = (answer.error ?? error) as never
      }
    })

    await host.permission.hook("evaluate", async (event) => {
      const { sessionID, agent, action, resources, metadata, source, effect, message } = event
      if (await isForeign(sessionID, action, resources)) return void Object.assign(event, { effect: "deny", message: FOREIGN })
      const answer = await ask("permission.evaluate", sessionID, { sessionID, agent, action, resources, metadata, source, effect, message })
      if (!answer) return
      if (answer.refuse !== undefined) Object.assign(event, { effect: "deny", message: answer.refuse })
      // Without a message the application has removed it.
      else if (answer.effect) Object.assign(event, { effect: answer.effect, message: answer.message })
    })

    await host.session.hook("model.request", async (event) => {
      const { sessionID, agent, model, kind, baseURL, headers } = event
      const isAdded = baseURL === NOWHERE && (await isOwn(model.providerID))
      const answer = await ask(REQUEST, sessionID, (owner) => {
        const own = isAdded && added.provider.get(model.providerID)?.owners.has(owner) === true
        return { sessionID, agent, model, kind, headers, own, baseURL: own ? undefined : baseURL }
      })
      if (!answer) return
      if (answer.refuse !== undefined) throw new Error(answer.refuse)
      event.baseURL = answer.baseURL
      event.headers = answer.headers
    })

    // Without an answer OpenCode goes on as if nobody had been asked.
    await host.session.hook("retry", async (event) => {
      const { sessionID, agent, model, error, attempt, decision } = event
      const answer = await ask(RETRY, sessionID, { sessionID, agent, model, error, attempt, decision })
      if (answer?.decision) event.decision = answer.decision
    })
    // The application adds a message to the session when the agent has to go on.
    await host.session.hook("experimental.idle", async ({ sessionID, background }) => {
      await ask(IDLE, sessionID, { sessionID, background })
    })

    await host.session.hook("prompt", async (event) => {
      // A run with hooks asks for this skill, which does not exist. So OpenCode refuses its prompt where no bridge takes it out.
      // It is the one of the session's registration: a prompt that comes late, after its run has ended, must not run without the hooks.
      // It also stays when something that the application adds cannot be used here.
      // OpenCode reads the files of a prompt before it looks for the skills, and can store them. So a refused prompt keeps nothing else.
      // The random part is new each time: the caller reads it, and with a skill of exactly that name OpenCode would take the prompt.
      const refuse = (reason: string) => void Object.assign(event, { prompt: { text: "", skills: [{ id: `${reason} (${crypto.randomUUID()})` }] }, metadata: undefined })
      const proof = event.prompt.skills?.find((skill) => PROOF.test(skill.id))
      if (proof) {
        const owner = owners.get(event.sessionID)
        if (!owner || owner.gone || proof.id !== `${ID}-${owner.id}`) return refuse(proof.id)
        await placeFor(owner)
        if ((await problemsOf(owner)).length > 0) return refuse(proof.id)
        event.prompt.skills = event.prompt.skills?.filter((skill) => skill !== proof)
      }
      const { sessionID, messageID, prompt, metadata, delivery } = event
      const answer = await ask(PROMPT, sessionID, { sessionID, messageID, ...prompt, metadata, delivery })
      if (!answer) return
      // An error would reach the caller without its text, and end the turn of a model that prompts a subagent. A missing skill refuses only the prompt.
      if (answer.refuse !== undefined) return refuse(`${ID}: ${answer.refuse}`)
      const { text, files, agents, skills, ...rest } = answer.prompt
      Object.assign(event, { prompt: { text, files, agents, skills }, metadata: rest.metadata, delivery: rest.delivery })
    })
    // The session can have moved here, and OpenCode looks up the model after this hook. The sessions of others do not depend on this.
    await host.session.hook("experimental.step", async (event) => {
      const [owner] = await liveOf(event.sessionID)
      if (!owner) return
      await placeFor(owner)
      const [problem] = await problemsOf(owner)
      if (problem) throw new Error(`The application's ${problem.kind === "mcp" ? "MCP server" : problem.kind} '${problem.id}' cannot be used in this directory any more, ${LATER[problem.reason] ?? `because ${problem.reason}`}`)
      const answer = await ask(STEP, event.sessionID, { sessionID: event.sessionID, first: event.first, messages: event.messages })
      if (answer?.messages) event.messages.splice(0, event.messages.length, ...answer.messages)
    })

    // OpenCode lists the subagents that the agent may start, and looks only at the agent's rules. The run's session has a rule of its own.
    const listSubagents = async (event: { readonly sessionID: string; readonly tools?: Data }) => {
      const tool = event.tools?.subagent
      const [owner] = tool ? await liveOf(event.sessionID) : []
      if (!owner) return
      const lines = [...owner.adds.agent]
        .sort(([a], [b]) => (a < b ? -1 : 1))
        .filter(([id, agent]) => added.agent.get(id)?.owners.has(owner) && !agent.hidden && (agent.mode ?? "primary") !== "primary")
        .map(([id, agent]) => `- ${id}: ${agent.description ?? "This subagent should only be called when explicitly requested."}`)
      if (lines.length > 0) tool.description = [tool.description, ...(tool.description.includes(HEADING) ? [] : ["", HEADING]), ...lines].join("\n")
    }
    for (const name of ["context", "compaction", "generate"] as const) await host.session.hook(name, listSubagents as never)

    /**
     * OpenCode offers the functions of an application to every session in the directory. The model of another one calls them, too, and only gets a refusal.
     * This saves such calls and protects nothing: the package itself refuses them. So when something fails here, the request keeps all functions.
     */
    const hideFunctionsOfOthers = async ({ sessionID, tools }: { readonly sessionID: string; readonly tools?: Data }) => {
      if (!tools || !Object.keys(tools).some((name) => name.startsWith("app_"))) return
      try {
        const own = new Set<string>()
        for await (const current of lineOf(sessionID)) own.add(connectionOf(current))
        // OpenCode lists every server but the connection of an application. So somebody's server with such a name stays.
        const servers = new Set((await host.mcp.list()).data.map((server) => server.name as string))
        for (const { id, options } of await host.tool.list()) {
          const name = options?.namespace ?? ""
          if (/^app_[0-9a-f]{10}$/.test(name) && !own.has(name) && !servers.has(name)) delete tools[id]
        }
      } catch {}
    }
    for (const name of ["context", "compaction", "generate"] as const) await host.session.hook(name, hideFunctionsOfOthers as never)

    // After the list of subagents, so that the application gets the whole request.
    await host.session.hook("context", async (event) => {
      const { sessionID, agent, model, system, messages, tools, options } = event
      // A session that is refused without this hook is refused a moment later, in `model.request`.
      if (!(await liveOf(sessionID)).some((owner) => owner.hooks.has(CONTEXT))) return
      const assets: unknown[] = []
      const content = JSON.stringify({ sessionID, agent, model, system, messages, tools, options }, function (this: Data, name, value) {
        const original = this[name]
        const isAsset = original?.source && Object.getPrototypeOf(original) !== Object.prototype
        return isAsset ? { [ASSET]: assets.push(original) - 1, mediaType: original.mediaType } : value
      })
      const answer = await ask(CONTEXT, sessionID, content)
      if (!answer) return
      if (answer.refuse !== undefined) throw new Error(answer.refuse)
      // Only the parts that the application changed. The others stay with their objects.
      const changed = JSON.parse(JSON.stringify(answer.context), (_, value) => assets[value?.[ASSET]] ?? value)
      // OpenCode knows a tool that another plugin has renamed only by the object of its definition.
      for (const name of Object.keys(changed.tools ?? {})) if (Object.hasOwn(tools, name)) changed.tools[name] = Object.assign(tools[name], changed.tools[name])
      Object.assign(event, changed)
    })

    // The registrations stay when OpenCode loads the bridge again. The application's next call goes to the new copy, or its time runs out.
  },
} satisfies Plugin
