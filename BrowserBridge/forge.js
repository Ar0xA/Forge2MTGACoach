// Read the same state messages as the Forge web client. Do not send game actions.
(() => {
    if (location.pathname !== "/" || window !== top || !["localhost","127.0.0.1"].includes(location.hostname)) return;
    const Native = window.WebSocket;
    let current, timer, root, local, visible, seq, session;
    const objects = new Map();
    const get = ref => objects.get(ref?.ref);
    const list = refs => (refs ?? []).map(get).filter(Boolean);
    const zones = ["Hand", "Battlefield", "Graveyard", "Exile", "Command", "Library"];
    const endpoint = "http://127.0.0.1:36744/forge/";
    let busy = false, dirty = false;

    function card(c) {
        const face = visible.has(c.key) && !c.Facedown ? get(c.CurrentState) : null;
        return { id: c.key, name: face?.Name || "", text: face?.OracleText, type: face?.Type, cost: face?.ManaCost, tapped: !!c.Tapped, damage: c.Damage || 0,
            power: Number.isInteger(face?.Power) ? face.Power : null, toughness: Number.isInteger(face?.Toughness) ? face.Toughness : null, counters: c.Counters || {},
            commander: !!c.IsCommander, attacking: !!c.Attacking, blocking: !!c.Blocking,
            owner: c.Owner?.ref, controller: c.Controller?.ref };
    }

    function snapshot() {
        const game = objects.get(root);
        if (!game || local.length !== 1 || game.Players?.length < 2) return null;
        const players = list(game.Players).map(p => {
            const mine = local.includes(p.key);
            const cards = {};
            for (const zone of zones) {
                const entries = list(p[zone]);
                // Never export library order or another player's private hand.
                if (zone !== "Library" && (zone !== "Hand" || mine)) cards[zone] = entries.map(card);
            }
            return { id: p.key, name: p.Name, life: p.Life ?? 0, mana: p.Mana || {},
                counters: p.Counters || {}, priority: !!p.HasPriority, hand: p.Hand?.length ?? 0,
                library: p.Library?.length ?? 0, cards,
                commanderDamage: (p.CommanderDamage ?? []).map(d => ({ id: d.card?.ref ?? 0, amount: d.value })),
                commanderCasts: (p.CommanderCast ?? []).map(d => ({ id: d.card?.ref ?? 0, amount: d.value })) };
        });
        if (!players.some(p => p.id === local[0])) return null;
        return { session, seq, local, players, active: game.PlayerTurn?.ref,
            turn: game.Turn || 0, phase: game.Phase || "",
            stack: list(game.Stack).map(item => ({ id: item.key, source: get(item.SourceCard)?.key,
                player: item.ActivatingPlayer?.ref })) };
    }

    async function publish() {
        if (busy) { dirty = true; return; }
        dirty = false;
        busy = true;
        try {
            const state = snapshot();
            await fetch(endpoint, { method: "POST", mode: "cors", credentials: "omit",
                body: JSON.stringify(state ?? { session, waiting: true }), signal: AbortSignal.timeout(2500) });
        } catch { /* The desktop app can start after Forge. Retry on the next heartbeat. */ }
        finally { busy = false; if (dirty) queueMicrotask(publish); }
    }

    function receive(event) {
        if (event.currentTarget !== current || typeof event.data !== "string") return;
        let msg;
        try { msg = JSON.parse(event.data); } catch { return; }
        if (msg.t === "gameOver") { objects.clear(); root = null; seq++; publish(); return; }
        if (msg.t !== "state") return;
        if (msg.full) {
            objects.clear();
            root = msg.root;
        }
        if (root == null) return;
        for (const [id, data] of Object.entries(msg.newObjects ?? {}))
            objects.set(Number(id), { ...data, key: Number(id) });
        for (const [id, changes] of Object.entries(msg.deltas ?? {})) {
            const target = objects.get(Number(id));
            if (!target) continue;
            for (const [key, value] of Object.entries(changes)) {
                if (value === null) delete target[key];
                else target[key] = value;
            }
        }
        visible = new Set(msg.visible);
        local = msg.localPlayers ?? [];
        // Forge also emits unnumbered frames during resync. Count arrivals per socket.
        seq++;
        publish();
    }

    window.WebSocket = new Proxy(Native, {
        construct(target, args) {
            const socket = Reflect.construct(target, args);
            const url = new URL(socket.url);
            if (url.host === location.host && url.pathname === "/ws" && url.searchParams.has("client")) {
                current = socket;
                root = null;
                objects.clear();
                session = crypto.randomUUID();
                seq = 0;
                socket.addEventListener("message", receive);
                clearInterval(timer);
                timer = setInterval(publish, 1200);
                socket.addEventListener("close", () => {
                    if (socket !== current) return;
                    clearInterval(timer);
                    objects.clear();
                    root = null;
                    publish();
                });
            }
            return socket;
        }
    });
})();
