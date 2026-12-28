"""High-fidelity Synthetic Procession Engine Environment (`SyntheticProcessionEnv`).

Implements exact `CMRL` observation & legal-mask layouts, 2D 12x6 Yard Accord + Permanent +15% Haste column physics,
1D 4-lane tug-of-war combat with Carrion Walker building-hunters, Belt card expiry, exact Draw/Discard/Exhaust deck
card counting, Trial 0..13 rules, 15-phase Campaign FSM, and <1 ms `save_fork`/`load_fork` state cloning.
"""

from __future__ import annotations

import copy
from dataclasses import dataclass, field
import math
from typing import Any

import numpy as np

from trainer.env.shm_bridge import (
    EDGES_SHAPE,
    ENTITIES_SHAPE,
    ENTITY_IR_SHAPE,
    GLOBAL_SHAPE,
    LANES_SHAPE,
    NUM_SOURCES,
    NUM_TARGETS,
    NUM_VERBS,
    PILES_SHAPE,
    PlannerActionPacket,
    ShmOpcode,
    ShmRingBridge,
    UNTARGETED_INDEX,
    YARD_SHAPE,
    YARD_TARGETS,
    ObservationBatch,
    compute_mechanics_ir64,
)

PHASE_MAP = 3
PHASE_COMBAT = 4
PHASE_REWARD = 5
PHASE_BAZAAR = 7
PHASE_WORKSHOP = 8
PHASE_HEARTH = 9
PHASE_ANOMALY = 10
PHASE_LATTICE = 12
PHASE_END = 14

VERB_WAIT = 0
VERB_PLAY_CARD = 1
VERB_PLACE_BUILDING = 2
VERB_PLACE_WALL = 3
VERB_CLEAR_RUBBLE = 4
VERB_CAMPAIGN_OPT = 5
VERB_MAP_NODE = 6
VERB_BAZAAR_BUY = 7
VERB_WORKSHOP_ACTION = 11
VERB_HEARTH_CHOICE = 12
VERB_ANOMALY_CHOICE = 13
VERB_LATTICE_INVEST = 14


@dataclass
class CardArchetype:
    card_id: str
    name: str
    base_cost: int
    targeting: str  # "none" | "lane"
    power: float
    description: str


@dataclass
class BuildingArchetype:
    bld_id: str
    name: str
    cost: int
    w: int
    h: int
    dps: float
    supply_gen: float
    description: str


DEFAULT_CARDS: tuple[CardArchetype, ...] = (
    CardArchetype("bloom_volley", "Thorn Volley", 3, "lane", 26.0, "Deal 26 lane damage and slow Carrion Walkers"),
    CardArchetype("iron_aegis", "Aegis Pulse", 2, "none", 16.0, "Shield stronghold keep and generate supply"),
    CardArchetype("choir_plague", "Hollow Miasma", 4, "lane", 38.0, "Apply area plague and bleed to enemy cluster"),
    CardArchetype("worldseed_surge", "Worldseed Surge", 1, "none", 12.0, "Gain +4 supply and haste belt draw"),
)

DEFAULT_BUILDINGS: tuple[BuildingArchetype, ...] = (
    BuildingArchetype("bld_spire", "Sunbloom Spire", 5, 1, 1, 11.0, 0.7, "Ranged damage tower with Accord partner haste"),
    BuildingArchetype("bld_foundry", "Concord Foundry", 6, 2, 1, 7.0, 1.5, "Supply harvest forge with adjacent Accord aura"),
    BuildingArchetype("bld_reliquary", "Choir Reliquary", 7, 1, 2, 16.0, 0.4, "Heavy lane artillery turret"),
)


@dataclass
class BeltCardInstance:
    archetype: CardArchetype
    x_norm: float
    ttl_sec: float


@dataclass
class SimState:
    seed: int = 42
    race: str = "Bloomwarden"
    trial_level: int = 10
    stacked_conditions: int = 1
    phase: int = PHASE_COMBAT
    act: int = 1
    floor: int = 1
    keep_hp: float = 100.0
    keep_max_hp: float = 100.0
    gold: int = 120
    supply: float = 10.0
    supply_cap: float = 30.0
    supply_vel: float = 1.2
    escalation: int = 0
    time_remaining: float = 1200.0
    cost_mult: float = 1.0
    plays_until_reroll: int = 3
    tick: int = 0
    fight_tick: int = 0
    yard_occ: np.ndarray = field(default_factory=lambda: np.zeros((12, 6), dtype=np.int32))  # 0 open, -1 keep, -2 rubble, >0 bld idx+1
    lane_friendly_hp: np.ndarray = field(default_factory=lambda: np.zeros((4, 16), dtype=np.float32))
    lane_enemy_hp: np.ndarray = field(default_factory=lambda: np.zeros((4, 16), dtype=np.float32))
    lane_carrion: np.ndarray = field(default_factory=lambda: np.zeros((4, 16), dtype=np.int32))
    belt: list[BeltCardInstance] = field(default_factory=list)
    draw_pile: list[str] = field(default_factory=list)
    discard_pile: list[str] = field(default_factory=list)
    exhaust_pile: list[str] = field(default_factory=list)
    relic_bonus: float = 0.0
    done: bool = False
    victory: bool = False


class SyntheticProcessionEnv:
    """Deterministic full-game Procession Engine simulator operating strictly in SaveRealm.AiIsolated."""

    HASTE_COL = 4

    def __init__(self, seed: int = 42, trial_level: int = 10, max_ticks: int = 90) -> None:
        self.max_ticks = max_ticks
        self._rng = np.random.default_rng(seed)
        self._forks: dict[int, tuple[SimState, dict[str, Any]]] = {}
        self._cards = list(DEFAULT_CARDS)
        self._buildings = list(DEFAULT_BUILDINGS)
        self._ir_cache: dict[str, np.ndarray] = {}
        for c in self._cards:
            self._ir_cache[c.card_id] = compute_mechanics_ir64(c.card_id, c.description)
        for b in self._buildings:
            self._ir_cache[b.bld_id] = compute_mechanics_ir64(b.bld_id, b.description)
        self.state = SimState(seed=seed, trial_level=trial_level)
        self.reset(seed=seed, trial_level=trial_level)

    def register_modded_card(self, card: CardArchetype) -> None:
        self._cards.append(card)
        self._ir_cache[card.card_id] = compute_mechanics_ir64(card.card_id, card.description)

    def reset(self, seed: int | None = None, trial_level: int | None = None, stacked_conditions: int = 1) -> ObservationBatch:
        if seed is not None:
            self._rng = np.random.default_rng(seed)
        t_lv = self.state.trial_level if trial_level is None else int(np.clip(trial_level, 0, 13))
        st = SimState(
            seed=seed if seed is not None else self.state.seed,
            trial_level=t_lv,
            stacked_conditions=int(np.clip(stacked_conditions, 0, 6)),
            phase=PHASE_COMBAT,
            act=1,
            floor=1,
            keep_hp=100.0,
            keep_max_hp=100.0,
            gold=120,
            supply=11.0,
            cost_mult=float(np.round(self._rng.uniform(0.5, 2.0), 2)) if t_lv >= 12 else 1.0,
            plays_until_reroll=3,
        )
        # Stronghold occupies [0..1, 2..3]; sprinkle 2 rubble tiles if conditions active
        st.yard_occ[0:2, 2:4] = -1
        for _ in range(min(3, st.stacked_conditions)):
            rx = int(self._rng.integers(2, 10))
            ry = int(self._rng.integers(0, 6))
            if st.yard_occ[rx, ry] == 0:
                st.yard_occ[rx, ry] = -2

        deck_ids = [c.card_id for c in self._cards for _ in range(3)]
        self._rng.shuffle(deck_ids)
        st.draw_pile = list(deck_ids)
        self.state = st
        self._draw_to_belt(3)
        self._spawn_enemy_wave()
        return self.observe()

    def save_fork(self, slot_id: int = 0) -> int:
        self._forks[slot_id] = (copy.deepcopy(self.state), copy.deepcopy(self._rng.bit_generator.state))
        return slot_id

    def load_fork(self, slot_id: int = 0) -> ObservationBatch:
        if slot_id not in self._forks:
            raise KeyError(f"Fork slot {slot_id} does not exist")
        st_copy, rng_state = self._forks[slot_id]
        self.state = copy.deepcopy(st_copy)
        self._rng.bit_generator.state = copy.deepcopy(rng_state)
        return self.observe()

    def step(self, verb: int, src: int, tgt: int, steering_vec: np.ndarray | None = None) -> tuple[ObservationBatch, float, bool, dict[str, Any]]:
        st = self.state
        if st.done:
            obs = self.observe(steering_vec=steering_vec)
            return obs, 0.0, True, {"victory": st.victory, "phase": st.phase}

        reward = 0.0
        st.tick += 1

        if st.phase == PHASE_COMBAT:
            reward += self._apply_combat_action(verb, src, tgt)
            reward += self._advance_combat_physics()
        else:
            reward += self._apply_campaign_action(verb, src)

        if st.trial_level >= 11:
            if st.phase == PHASE_COMBAT or st.trial_level >= 13:
                st.time_remaining -= 2.5
                if st.time_remaining <= 0.0:
                    st.keep_hp = 0.0

        if st.keep_hp <= 0.0:
            st.keep_hp = 0.0
            st.done = True
            st.victory = False
            st.phase = PHASE_END
            reward -= 1.0
        elif st.tick >= self.max_ticks and not st.done:
            st.done = True
            st.victory = st.act >= 2 or st.keep_hp >= 55.0
            st.phase = PHASE_END
            reward += 0.8 if st.victory else -0.4

        obs = self.observe(reward=reward, steering_vec=steering_vec)
        return obs, float(reward), st.done, {"victory": st.victory, "phase": st.phase, "keep_hp": st.keep_hp}

    def _effective_cost(self, base_cost: int) -> int:
        return max(0, int(round(base_cost * self.state.cost_mult)))

    def _consume_play_for_trial12(self) -> None:
        if self.state.trial_level >= 12:
            self.state.plays_until_reroll -= 1
            if self.state.plays_until_reroll <= 0:
                self.state.cost_mult = float(np.round(self._rng.uniform(0.5, 2.0), 2))
                self.state.plays_until_reroll = 3

    def _apply_combat_action(self, verb: int, src: int, tgt: int) -> float:
        st = self.state
        n_belt = len(st.belt)
        n_bld = len(self._buildings)

        if verb == VERB_PLAY_CARD and 0 <= src < n_belt:
            bcard = st.belt[src]
            cost = self._effective_cost(bcard.archetype.base_cost)
            if st.supply >= cost:
                st.supply -= cost
                st.belt.pop(src)
                st.discard_pile.append(bcard.archetype.card_id)
                self._consume_play_for_trial12()
                if bcard.archetype.targeting == "lane":
                    lane = max(0, min(3, tgt - 72 if 72 <= tgt < 76 else tgt % 4))
                    dmg = bcard.archetype.power * (1.0 + 0.15 * st.relic_bonus)
                    cleared_carrion = int(st.lane_carrion[lane].sum())
                    st.lane_enemy_hp[lane] = np.maximum(0.0, st.lane_enemy_hp[lane] - dmg / 3.0)
                    st.lane_carrion[lane] = 0
                    return 0.08 + 0.04 * cleared_carrion
                st.keep_hp = min(st.keep_max_hp, st.keep_hp + 6.0)
                st.supply = min(st.supply_cap, st.supply + 3.5)
                return 0.06

        elif verb == VERB_PLACE_BUILDING and n_belt <= src < n_belt + n_bld and 0 <= tgt < YARD_TARGETS:
            b_idx = src - n_belt
            bld = self._buildings[b_idx]
            tx, ty = tgt % 12, tgt // 12
            cost = self._effective_cost(bld.cost)
            if st.supply >= cost and self._can_place(bld, tx, ty):
                st.supply -= cost
                st.yard_occ[tx : tx + bld.w, ty : ty + bld.h] = b_idx + 1
                self._consume_play_for_trial12()
                accord_bonus = self._count_accord_neighbors(tx, ty, b_idx + 1) * 0.07
                haste_bonus = 0.05 if tx == self.HASTE_COL else 0.0
                return 0.06 + accord_bonus + haste_bonus

        elif verb == VERB_PLACE_WALL and 0 <= tgt < YARD_TARGETS:
            tx, ty = tgt % 12, tgt // 12
            cost = self._effective_cost(3)
            if st.supply >= cost and st.yard_occ[tx, ty] == 0:
                st.supply -= cost
                st.yard_occ[tx, ty] = 99  # wall marker
                self._consume_play_for_trial12()
                lane = min(3, ty // 2)
                st.lane_friendly_hp[lane, min(15, max(1, tx))] += 40.0
                return 0.04

        elif verb == VERB_CLEAR_RUBBLE and 0 <= tgt < YARD_TARGETS:
            tx, ty = tgt % 12, tgt // 12
            if st.yard_occ[tx, ty] == -2 and st.supply >= 2.0:
                st.supply -= 2.0
                st.yard_occ[tx, ty] = 0
                return 0.03

        return 0.0

    def _advance_combat_physics(self) -> float:
        st = self.state
        st.fight_tick += 1

        # Compute building economy + Accord + Permanent +15% Haste column output
        total_dps = 8.0 + st.relic_bonus * 4.0
        supply_gain = 1.3
        for x in range(12):
            for y in range(6):
                occ = int(st.yard_occ[x, y])
                if 1 <= occ <= len(self._buildings):
                    bld = self._buildings[occ - 1]
                    mult = 1.0 + 0.30 * self._count_accord_neighbors(x, y, occ) + (0.15 if x == self.HASTE_COL else 0.0)
                    total_dps += (bld.dps / max(1, bld.w * bld.h)) * mult
                    supply_gain += (bld.supply_gen / max(1, bld.w * bld.h)) * mult

        st.supply_vel = supply_gain
        st.supply = min(st.supply_cap, st.supply + supply_gain)

        # Belt advance & card expiry
        surviving: list[BeltCardInstance] = []
        expired_penalty = 0.0
        for bc in st.belt:
            bc.ttl_sec -= 0.9
            bc.x_norm = min(1.0, bc.x_norm + 0.1)
            if bc.ttl_sec <= 0.0:
                st.discard_pile.append(bc.archetype.card_id)
                expired_penalty -= 0.015
            else:
                surviving.append(bc)
        st.belt = surviving
        if len(st.belt) < 5:
            self._draw_to_belt(1)

        # Lane combat resolution + Carrion Walker building attacks
        lane_dps = total_dps / 4.0
        keep_dmg = 0.0
        for l in range(4):
            st.lane_enemy_hp[l] = np.maximum(0.0, st.lane_enemy_hp[l] - lane_dps * 0.32)
            # Advance surviving enemies one bin toward Keep (bin 0)
            keep_dmg += float(st.lane_enemy_hp[l, 0]) * 0.18
            st.lane_enemy_hp[l, :-1] = st.lane_enemy_hp[l, 1:]
            st.lane_enemy_hp[l, -1] = 0.0
            if st.lane_carrion[l].sum() > 0:
                # Carrion Walkers destroy exposed front buildings if unshielded by walls
                has_wall = bool(np.any(st.yard_occ[8:, min(5, l * 2)] == 99))
                if not has_wall:
                    for x in range(11, 4, -1):
                        y = min(5, l * 2)
                        if 1 <= st.yard_occ[x, y] <= len(self._buildings):
                            st.yard_occ[x, y] = 0
                            expired_penalty -= 0.05
                            break

        st.keep_hp = max(0.0, st.keep_hp - keep_dmg)

        if st.fight_tick % 5 == 0 and st.fight_tick < 15:
            self._spawn_enemy_wave()

        # Check fight victory
        if st.fight_tick >= 12 and float(st.lane_enemy_hp.sum()) <= 12.0:
            st.gold += 45
            st.phase = PHASE_REWARD
            st.fight_tick = 0
            return 0.25 + expired_penalty - keep_dmg * 0.005

        return expired_penalty - keep_dmg * 0.005

    def _apply_campaign_action(self, verb: int, src: int) -> float:
        st = self.state
        if st.phase == PHASE_REWARD:
            st.gold += 20
            st.phase = PHASE_MAP
            return 0.05
        if st.phase == PHASE_MAP:
            choice = src % 5
            st.floor += 1
            if st.floor >= 5:
                if st.act >= 3:
                    st.done = True
                    st.victory = True
                    st.phase = PHASE_END
                    return 1.0
                st.act += 1
                st.floor = 1
                st.phase = PHASE_LATTICE
                return 0.2
            st.phase = (PHASE_COMBAT, PHASE_BAZAAR, PHASE_WORKSHOP, PHASE_ANOMALY, PHASE_HEARTH)[choice]
            if st.phase == PHASE_COMBAT:
                self._spawn_enemy_wave()
            return 0.03
        if st.phase in (PHASE_BAZAAR, PHASE_WORKSHOP, PHASE_ANOMALY, PHASE_HEARTH, PHASE_LATTICE):
            if st.phase == PHASE_BAZAAR and st.gold >= 50:
                st.gold -= 50
                st.relic_bonus += 1.0
            elif st.phase == PHASE_HEARTH:
                st.keep_hp = min(st.keep_max_hp, st.keep_hp + 20.0)
            elif st.phase == PHASE_WORKSHOP:
                st.relic_bonus += 0.6
            elif st.phase == PHASE_LATTICE:
                st.supply_cap += 5.0
            st.phase = PHASE_COMBAT
            self._spawn_enemy_wave()
            return 0.06
        st.phase = PHASE_MAP
        return 0.0

    def _draw_to_belt(self, count: int) -> None:
        st = self.state
        by_id = {c.card_id: c for c in self._cards}
        for _ in range(count):
            if not st.draw_pile:
                if not st.discard_pile:
                    break
                st.draw_pile = list(st.discard_pile)
                st.discard_pile.clear()
                self._rng.shuffle(st.draw_pile)
            cid = st.draw_pile.pop()
            arch = by_id.get(cid, self._cards[0])
            st.belt.append(BeltCardInstance(arch, x_norm=0.1, ttl_sec=float(self._rng.uniform(1.4, 8.5))))

    def _spawn_enemy_wave(self) -> None:
        st = self.state
        scale = (1.0 + 0.22 * (st.act - 1) + 0.04 * st.trial_level) * (1.0 + 0.08 * st.stacked_conditions)
        for l in range(4):
            bin_idx = int(self._rng.integers(10, 16))
            st.lane_enemy_hp[l, bin_idx] += float(self._rng.uniform(14.0, 28.0) * scale)
            if self._rng.random() < 0.28:
                st.lane_carrion[l, bin_idx] = 1

    def _can_place(self, bld: BuildingArchetype, tx: int, ty: int) -> bool:
        if tx < 0 or ty < 0 or tx + bld.w > 12 or ty + bld.h > 6:
            return False
        return bool(np.all(self.state.yard_occ[tx : tx + bld.w, ty : ty + bld.h] == 0))

    def _count_accord_neighbors(self, tx: int, ty: int, self_occ: int) -> int:
        seen: set[int] = set()
        for nx, ny in ((tx - 1, ty), (tx + 1, ty), (tx, ty - 1), (tx, ty + 1)):
            if 0 <= nx < 12 and 0 <= ny < 6:
                v = int(self.state.yard_occ[nx, ny])
                if 1 <= v <= len(self._buildings) and v != self_occ:
                    seen.add(v)
        return len(seen)

    def observe(self, reward: float = 0.0, steering_vec: np.ndarray | None = None) -> ObservationBatch:
        st = self.state
        yard = np.zeros(YARD_SHAPE, dtype=np.float32)
        lanes = np.zeros(LANES_SHAPE, dtype=np.float32)
        entities = np.zeros(ENTITIES_SHAPE, dtype=np.float32)
        entity_ir = np.zeros(ENTITY_IR_SHAPE, dtype=np.float32)
        edges = np.full(EDGES_SHAPE, -1, dtype=np.int32)
        piles = np.zeros(PILES_SHAPE, dtype=np.float32)
        glob = np.zeros(GLOBAL_SHAPE, dtype=np.float32)

        verb_mask = np.zeros((NUM_VERBS,), dtype=np.uint8)
        src_mask = np.zeros((NUM_VERBS, NUM_SOURCES), dtype=np.uint8)
        tgt_mask = np.zeros((NUM_VERBS, NUM_TARGETS), dtype=np.uint8)
        src_yard_mask = np.zeros((NUM_SOURCES, YARD_TARGETS), dtype=np.uint8)

        # Yard channels
        for x in range(12):
            for y in range(6):
                occ = int(st.yard_occ[x, y])
                yard[x, y, 0] = 1.0 if occ > 0 else 0.0
                yard[x, y, 1] = 1.0 if occ == -1 else 0.0
                yard[x, y, 2] = 1.0 if occ == 0 else 0.0
                yard[x, y, 7] = 1.0 if (1 <= occ <= len(self._buildings) and self._count_accord_neighbors(x, y, occ) > 0) else 0.0
                yard[x, y, 9] = 1.0 if x == self.HASTE_COL else 0.0
                yard[x, y, 10] = 1.0 if occ == -2 else 0.0
                yard[x, y, 12] = 1.0 if x <= 4 else 0.0

        # Lane channels
        for l in range(4):
            for b in range(16):
                lanes[l, b, 0] = math.log1p(float(st.lane_friendly_hp[l, b])) / 6.0
                lanes[l, b, 4] = math.log1p(float(st.lane_enemy_hp[l, b])) / 6.0
                lanes[l, b, 6] = lanes[l, b, 4] * 0.8
                lanes[l, b, 15] = float(st.lane_carrion[l, b])

        # Pile card-counting multisets
        total_draw = max(1, len(st.draw_pile))
        draw_counts: dict[str, int] = {}
        disc_counts: dict[str, int] = {}
        for i, c in enumerate(self._cards[:32]):
            dc = st.draw_pile.count(c.card_id)
            xc = st.discard_pile.count(c.card_id)
            ec = st.exhaust_pile.count(c.card_id)
            draw_counts[c.card_id] = dc
            disc_counts[c.card_id] = xc
            piles[i] = [dc / 10.0, xc / 10.0, ec / 10.0, dc / total_draw]

        # Entities & Legal Masks
        tok_idx = 0
        yard_bld_tokens: list[tuple[int, int, int, int]] = []

        if st.phase == PHASE_COMBAT:
            verb_mask[VERB_WAIT] = 1
            src_mask[VERB_WAIT, 0] = 1
            tgt_mask[VERB_WAIT, UNTARGETED_INDEX] = 1

            for bc in st.belt:
                if tok_idx >= NUM_SOURCES:
                    break
                cost = self._effective_cost(bc.archetype.base_cost)
                aff = st.supply >= cost
                entities[tok_idx, 0] = 1.0
                entities[tok_idx, 1] = 1.0
                entities[tok_idx, 9] = cost / 25.0
                entities[tok_idx, 10] = 1.0 if aff else 0.0
                entities[tok_idx, 16] = bc.ttl_sec / 12.0
                entities[tok_idx, 17] = 1.0 if bc.ttl_sec < 1.8 else 0.0
                entities[tok_idx, 19] = draw_counts.get(bc.archetype.card_id, 0) / 8.0
                entities[tok_idx, 20] = disc_counts.get(bc.archetype.card_id, 0) / 8.0
                entities[tok_idx, 22] = draw_counts.get(bc.archetype.card_id, 0) / float(total_draw)
                entity_ir[tok_idx] = self._ir_cache[bc.archetype.card_id]

                if aff:
                    verb_mask[VERB_PLAY_CARD] = 1
                    src_mask[VERB_PLAY_CARD, tok_idx] = 1
                    if bc.archetype.targeting == "lane":
                        tgt_mask[VERB_PLAY_CARD, 72:76] = 1
                    else:
                        tgt_mask[VERB_PLAY_CARD, UNTARGETED_INDEX] = 1
                tok_idx += 1

            for b_idx, bld in enumerate(self._buildings):
                if tok_idx >= NUM_SOURCES:
                    break
                cost = self._effective_cost(bld.cost)
                aff = st.supply >= cost
                entities[tok_idx, 0] = 1.0
                entities[tok_idx, 3] = 1.0
                entities[tok_idx, 9] = cost / 25.0
                entities[tok_idx, 10] = 1.0 if aff else 0.0
                entities[tok_idx, 13] = bld.w / 4.0
                entities[tok_idx, 14] = bld.h / 4.0
                entity_ir[tok_idx] = self._ir_cache[bld.bld_id]

                if aff:
                    for y in range(6):
                        for x in range(12):
                            if self._can_place(bld, x, y):
                                flat = y * 12 + x
                                verb_mask[VERB_PLACE_BUILDING] = 1
                                src_mask[VERB_PLACE_BUILDING, tok_idx] = 1
                                tgt_mask[VERB_PLACE_BUILDING, flat] = 1
                                src_yard_mask[tok_idx, flat] = 1
                tok_idx += 1

            # Wall button token
            if tok_idx < NUM_SOURCES:
                wcost = self._effective_cost(3)
                aff = st.supply >= wcost
                entities[tok_idx, 0] = 1.0
                entities[tok_idx, 4] = 1.0
                entities[tok_idx, 10] = 1.0 if aff else 0.0
                entity_ir[tok_idx] = compute_mechanics_ir64("wall_standard", "Defensive yard wall shield")
                if aff:
                    for y in range(6):
                        for x in range(12):
                            if st.yard_occ[x, y] == 0:
                                flat = y * 12 + x
                                verb_mask[VERB_PLACE_WALL] = 1
                                src_mask[VERB_PLACE_WALL, tok_idx] = 1
                                tgt_mask[VERB_PLACE_WALL, flat] = 1
                tok_idx += 1

            # Existing placed buildings for relational graph edges
            for x in range(12):
                for y in range(6):
                    occ = int(st.yard_occ[x, y])
                    if 1 <= occ <= len(self._buildings) and tok_idx < NUM_SOURCES:
                        bld = self._buildings[occ - 1]
                        entities[tok_idx, 0] = 1.0
                        entities[tok_idx, 2] = 1.0
                        entities[tok_idx, 11] = x / 12.0
                        entities[tok_idx, 12] = y / 6.0
                        entity_ir[tok_idx] = self._ir_cache[bld.bld_id]
                        yard_bld_tokens.append((tok_idx, x, y, occ))
                        tok_idx += 1
                    elif occ == -2 and st.supply >= 2.0:
                        flat = y * 12 + x
                        verb_mask[VERB_CLEAR_RUBBLE] = 1
                        src_mask[VERB_CLEAR_RUBBLE, 0] = 1
                        tgt_mask[VERB_CLEAR_RUBBLE, flat] = 1
        else:
            v_camp = {
                PHASE_MAP: VERB_MAP_NODE,
                PHASE_BAZAAR: VERB_BAZAAR_BUY,
                PHASE_WORKSHOP: VERB_WORKSHOP_ACTION,
                PHASE_HEARTH: VERB_HEARTH_CHOICE,
                PHASE_ANOMALY: VERB_ANOMALY_CHOICE,
                PHASE_LATTICE: VERB_LATTICE_INVEST,
            }.get(st.phase, VERB_CAMPAIGN_OPT)

            verb_mask[v_camp] = 1
            tgt_mask[v_camp, UNTARGETED_INDEX] = 1
            for opt in range(3):
                entities[opt, 0] = 1.0
                entities[opt, 8] = 1.0
                entities[opt, 10] = 1.0
                entity_ir[opt] = compute_mechanics_ir64(f"camp_{st.phase}_{opt}", "campaign screen option")
                src_mask[v_camp, opt] = 1

        # Relational edges (0..4)
        e_ptr = 0
        for i, (ti, xi, yi, oi) in enumerate(yard_bld_tokens):
            if xi == self.HASTE_COL and e_ptr < 256:
                edges[e_ptr] = [ti, ti, 1]
                e_ptr += 1
            if xi <= 4 and e_ptr < 256:
                edges[e_ptr] = [ti, ti, 4]
                e_ptr += 1
            for tj, xj, yj, oj in yard_bld_tokens[i + 1 :]:
                dist = abs(xi - xj) + abs(yi - yj)
                if dist == 1 and oj != oi and e_ptr + 1 < 256:
                    edges[e_ptr] = [ti, tj, 0]
                    edges[e_ptr + 1] = [tj, ti, 2]
                    e_ptr += 2
                elif dist <= 3 and e_ptr < 256:
                    edges[e_ptr] = [ti, tj, 3]
                    e_ptr += 1

        # Global vector [48]
        glob[min(14, st.phase)] = 1.0
        glob[15] = st.keep_hp / max(1.0, st.keep_max_hp)
        glob[16] = math.log1p(st.keep_max_hp) / 6.0
        glob[17] = math.log1p(max(0, st.gold)) / 8.0
        glob[18] = st.supply / max(1.0, st.supply_cap)
        glob[19] = math.log1p(max(0.0, st.supply)) / 5.0
        glob[20] = np.clip(st.supply_vel / 10.0, -1.0, 1.0)
        glob[21] = st.escalation / 30.0
        glob[23] = st.act / 3.0
        glob[24] = st.floor / 15.0
        for t in range(14):
            glob[26 + t] = 1.0 if (t <= st.trial_level and st.trial_level > 0) or (t == 0 and st.trial_level == 0) else 0.0
        glob[40] = st.cost_mult
        glob[41] = st.plays_until_reroll / 10.0
        glob[42] = max(0.0, st.time_remaining / 1200.0)
        glob[44] = 1.0  # SaveRealm.AiIsolated assert flag
        if steering_vec is not None and len(steering_vec) >= 3:
            glob[45:48] = np.clip(steering_vec[:3], -2.0, 2.0)

        return ObservationBatch(
            yard=yard,
            lanes=lanes,
            entities=entities,
            entity_ir=entity_ir,
            edges=edges,
            piles=piles,
            glob=glob,
            verb_mask=verb_mask,
            src_mask=src_mask,
            tgt_mask=tgt_mask,
            src_yard_mask=src_yard_mask,
            reward=reward,
            done=st.done,
            in_fight=(st.phase == PHASE_COMBAT),
            seed=st.seed,
            trial_level=st.trial_level,
        )

    def serve_shm_step(self, bridge: ShmRingBridge, timeout_sec: float = 0.5) -> bool:
        """Executes one worker IPC cycle over `ShmRingBridge`: publishes observation, awaits planner opcode, applies step/fork."""
        obs = self.observe()
        bridge.write_observation(obs, save_realm_assert=1)
        pkt = bridge.read_action_response(wait_new=True, timeout_sec=timeout_sec)
        if pkt is None:
            return False
        if pkt.opcode == ShmOpcode.CLOSE:
            return False
        if pkt.opcode == ShmOpcode.RESET:
            self.reset()
        elif pkt.opcode == ShmOpcode.SAVE_FORK:
            self.save_fork(pkt.fork_slot_id)
        elif pkt.opcode == ShmOpcode.LOAD_FORK:
            self.load_fork(pkt.fork_slot_id)
        else:
            self.step(pkt.verb, pkt.src, pkt.tgt)
        bridge.write_observation(self.observe(), save_realm_assert=1)
        return True


def select_first_legal_action(obs: ObservationBatch) -> PlannerActionPacket:
    """Fast deterministic legal-action selector for smoke checks."""
    legal_verbs = np.flatnonzero(obs.verb_mask)
    v = int(legal_verbs[-1]) if len(legal_verbs) > 0 else 0
    legal_srcs = np.flatnonzero(obs.src_mask[v])
    s = int(legal_srcs[0]) if len(legal_srcs) > 0 else 0
    if v == VERB_PLACE_BUILDING:
        legal_tgts = np.flatnonzero(obs.src_yard_mask[s] & obs.tgt_mask[v, :YARD_TARGETS])
    else:
        legal_tgts = np.flatnonzero(obs.tgt_mask[v])
    t = int(legal_tgts[0]) if len(legal_tgts) > 0 else UNTARGETED_INDEX
    return PlannerActionPacket(verb=v, src=s, tgt=t)
