<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useData, withBase } from 'vitepress'
import { RAIL, REPO, pageOf, type RailLink } from '../rail'

defineProps<{ mobile?: boolean }>()
const expanded = ref<Record<string, boolean>>({})
const { page } = useData()
const rail = ref<HTMLElement | null>(null)
const current = computed(() => page.value.relativePath)
const isCurrent = (item: RailLink) => pageOf(item.link) === current.value
const isExpanded = (item: RailLink) => expanded.value[item.link] ?? (isCurrent(item) || item.children?.some(isCurrent))

async function toggleSection(item: RailLink, event: MouseEvent) {
  const button = event.currentTarget as HTMLButtonElement
  expanded.value[item.link] = !isExpanded(item)
  if (!expanded.value[item.link]) return
  await nextTick()
  if (rail.value) rail.value.scrollTop = button.offsetTop - 8
}

function revealCurrent() {
  const nav = rail.value
  const active = nav?.querySelector<HTMLElement>('[aria-current="page"]')
  if (!nav || !active) return
  if (active.offsetTop < nav.scrollTop || active.offsetTop + active.offsetHeight > nav.scrollTop + nav.clientHeight) {
    nav.scrollTop = active.offsetTop - nav.clientHeight / 2
  }
}

watch(current, () => nextTick(revealCurrent))
onMounted(() => {
  document.fonts.ready.then(revealCurrent)
  addEventListener('resize', revealCurrent)
})
onUnmounted(() => removeEventListener('resize', revealCurrent))
</script>

<template>
  <nav ref="rail" class="rail" aria-label="Pages">
    <div v-for="group in RAIL" :key="group.label" class="section" role="group" :aria-label="group.label">
      <div class="group">
        {{ group.label }}<kbd v-if="group.key && !mobile">{{ group.key }}</kbd>
      </div>
      <template v-for="item in group.items" :key="item.link">
        <div class="link-row">
          <a
            class="tab"
            :href="withBase(item.link)"
            :aria-current="isCurrent(item) ? 'page' : undefined"
          >
            <svg viewBox="0 0 24 24" aria-hidden="true"><path :d="item.icon" /></svg>
            {{ item.text }}
          </a>
          <button
            v-if="mobile && item.children"
            class="disclosure"
            type="button"
            :aria-label="`${item.text} pages`"
            :aria-expanded="isExpanded(item)"
            aria-controls="api-pages"
            @click="toggleSection(item, $event)"
          >
            <svg viewBox="0 0 20 20" aria-hidden="true"><path d="m5 7.5 5 5 5-5" /></svg>
          </button>
        </div>
        <div
          v-if="item.children"
          :id="mobile ? 'api-pages' : undefined"
          class="children"
          :class="{ open: isExpanded(item) }"
          :inert="!isExpanded(item)"
        >
          <div>
            <a
              v-for="child in item.children"
              :key="child.link"
              class="tab child"
              :href="withBase(child.link)"
              :aria-current="isCurrent(child) ? 'page' : undefined"
              >{{ child.text }}</a
            >
          </div>
        </div>
      </template>
    </div>
    <a v-if="mobile" class="repo-link" :href="REPO">
      View on GitHub
      <svg viewBox="0 0 20 20" aria-hidden="true"><path d="M5 15 15 5M5 5h10v10" /></svg>
    </a>
  </nav>
</template>

<style scoped>
.rail {
  position: sticky;
  top: var(--pc-head-h);
  align-self: start;
  max-height: calc(100vh - var(--pc-head-h) - 76px);
  overflow-y: auto;
  overscroll-behavior: contain;
  scrollbar-width: thin;
  scrollbar-color: var(--pc-track) transparent;
  padding: 4px 16px 16px;
  scroll-padding: 6px;
}

.group {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 20px 12px 8px;
  font-size: 14px;
  color: var(--pc-text-3);
}

.section:first-child .group {
  padding-top: 0;
}

.group kbd {
  height: 20px;
  min-width: 28px;
  font-size: 11px;
}

.tab {
  display: flex;
  align-items: center;
  gap: 11px;
  padding: 10px 12px;
  min-height: 44px;
  border-radius: 4px;
  font-size: 17px;
  line-height: 1.3;
  color: var(--pc-text-2);
  text-decoration: none;
  transition: background-color 120ms ease;
}

.tab svg {
  flex: none;
  width: 19px;
  height: 19px;
  fill: none;
  stroke: currentColor;
  stroke-width: 1.65;
  stroke-linecap: round;
  stroke-linejoin: round;
}

.tab[aria-current] {
  background: var(--pc-accent);
  color: var(--pc-ink);
  font-weight: 700;
}

.tab[aria-current]::after {
  content: '';
  margin-left: auto;
  margin-right: 4px;
  width: 7px;
  height: 7px;
  border: solid currentColor;
  border-width: 1.5px 1.5px 0 0;
  transform: rotate(45deg);
  flex: none;
}

.tab:active {
  transform: scale(0.98);
}

.child {
  padding: 7px 12px 7px 32px;
  font-size: 15px;
}

.children {
  display: grid;
  grid-template-rows: 0fr;
  transition: grid-template-rows 220ms var(--pc-ease-out);
}

.children > div {
  overflow: hidden;
}

.children.open {
  grid-template-rows: 1fr;
}

@media (hover: hover) and (pointer: fine) {
  .tab:not([aria-current]):hover {
    color: var(--pc-text);
    background: rgb(255 255 255 / 7%);
  }
}

@media (max-width: 899px) {
  .rail {
    position: relative;
    top: auto;
    align-self: stretch;
    min-height: 0;
    max-height: none;
    padding: 0 12px max(12px, env(safe-area-inset-bottom));
  }

  .section {
    padding: 12px 0;
  }

  .section + .section,
  .repo-link {
    border-top: 1px solid var(--pc-border);
  }

  .group {
    padding: 0 12px 4px;
    font-weight: 500;
  }

  .link-row {
    display: flex;
    gap: 4px;
  }

  .tab {
    flex: 1;
    font-size: 16px;
  }

  .disclosure {
    display: grid;
    place-items: center;
    width: 44px;
    height: 44px;
    border-radius: 4px;
    color: var(--pc-text);
    background: var(--pc-row);
    border: 1px solid var(--pc-border);
    cursor: pointer;
  }

  .disclosure svg,
  .repo-link svg {
    width: 20px;
    height: 20px;
    fill: none;
    stroke: currentColor;
    stroke-width: 1.75;
    stroke-linejoin: round;
    stroke-linecap: round;
  }

  .disclosure[aria-expanded="true"] svg {
    transform: rotate(180deg);
  }

  .children {
    transition: none;
  }

  .child {
    margin-left: 20px;
    padding-left: 22px;
    font-size: 15px;
    outline-offset: -3px;
  }

  .child[aria-current]:focus-visible {
    outline-color: var(--pc-ink);
  }

  .repo-link {
    display: flex;
    justify-content: space-between;
    align-items: center;
    min-height: 52px;
    padding: 0 12px;
    font-size: 16px;
    font-weight: 500;
    color: var(--pc-text-2);
    text-decoration: none;
  }

  .disclosure:active,
  .repo-link:active {
    background: var(--pc-raised);
  }
}
</style>
