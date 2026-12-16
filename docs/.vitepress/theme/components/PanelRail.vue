<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useData, withBase } from 'vitepress'
import { RAIL, pageOf, type RailLink } from '../rail'

const { page } = useData()
const rail = ref<HTMLElement | null>(null)
const current = computed(() => page.value.relativePath)
const isCurrent = (item: RailLink) => pageOf(item.link) === current.value
const inside = (item: RailLink) => isCurrent(item) || item.children?.some(isCurrent)

function revealCurrent() {
  const nav = rail.value
  const active = nav?.querySelector<HTMLElement>('[aria-current="page"]')
  if (!nav || !active) return
  if (nav.scrollWidth > nav.clientWidth) {
    nav.scrollLeft = active.offsetLeft - (nav.clientWidth - active.offsetWidth) / 2
  } else if (active.offsetTop < nav.scrollTop || active.offsetTop + active.offsetHeight > nav.scrollTop + nav.clientHeight) {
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
    <template v-for="group in RAIL" :key="group.label">
      <div class="group">
        {{ group.label }}<kbd v-if="group.key">{{ group.key }}</kbd>
      </div>
      <template v-for="item in group.items" :key="item.link">
        <a
          class="tab"
          :href="withBase(item.link)"
          :aria-current="isCurrent(item) ? 'page' : undefined"
        >
          <svg viewBox="0 0 24 24" aria-hidden="true"><path :d="item.icon" /></svg>
          {{ item.text }}
        </a>
        <div v-if="item.children" class="children" :class="{ open: inside(item) }" :inert="!inside(item)">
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
    </template>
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

.group:first-child {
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
    top: var(--pc-head-h);
    z-index: 15;
    display: flex;
    align-items: center;
    gap: 4px;
    max-height: none;
    padding: 6px 16px;
    overflow-x: auto;
    overflow-y: hidden;
    background: var(--pc-bg);
    border-bottom: 1px solid var(--pc-border);
    scrollbar-width: none;
    mask-image: linear-gradient(90deg, transparent, black 14px, black calc(100% - 14px), transparent);
  }

  .rail::-webkit-scrollbar {
    display: none;
  }

  .group {
    display: none;
  }

  .tab {
    flex: none;
    padding: 8px 12px;
    gap: 8px;
    font-size: 16px;
    white-space: nowrap;
  }

  .child {
    padding: 9px 10px;
    font-size: 15px;
  }

  .children,
  .children > div {
    display: contents;
  }

  .children:not(.open) .tab {
    display: none;
  }

  .tab[aria-current]::after {
    display: none;
  }
}
</style>
