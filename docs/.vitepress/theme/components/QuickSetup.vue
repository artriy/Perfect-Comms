<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { withBase } from 'vitepress'
import { data as releases } from '../releases.data'
import PanelSegmented from './PanelSegmented.vue'
import PanelSelector from './PanelSelector.vue'

type Platform = 'desktop' | 'android'
type Step = 'bepinex' | 'folder' | 'antivirus' | 'game' | 'starlight' | 'mic'

const latest = releases[0]
const versionOptions = [...releases].reverse().map((release) => ({ value: release.tag, label: release === latest ? `${release.tag} (latest)` : release.tag }))
const platforms: { value: Platform; label: string }[] = [
  { value: 'desktop', label: 'Desktop' },
  { value: 'android', label: 'Android' },
]
const bepinexChoices = [
  { value: 'have', label: 'Installed' },
  { value: 'none', label: 'Missing' },
] as const

const tag = ref(latest.tag)
const platform = ref<Platform>('desktop')
const bepinex = ref<'have' | 'none'>('have')
const antivirusOpen = ref(false)
const downloadStarted = ref(false)
const done = reactive<Record<Step, boolean>>({ bepinex: false, folder: false, antivirus: false, game: false, starlight: false, mic: false })

const release = computed(() => releases.find((entry) => entry.tag === tag.value)!)
const download = computed(() => platform.value === 'desktop' ? release.value.desktop : null)
const fileName = computed(() => download.value?.split('/').pop() ?? '')
const steps = computed<Step[]>(() => (platform.value === 'desktop' ? ['bepinex', 'folder', 'antivirus', 'game'] : ['starlight', 'mic']))
const completed = computed(() => steps.value.filter((step) => done[step]).length)
const ready = computed(() => completed.value === steps.value.length)

function toggle(step: Step) {
  done[step] = !done[step]
}

watch([tag, platform], () => (downloadStarted.value = false))

onMounted(() => {
  if (/Android/i.test(navigator.userAgent)) platform.value = 'android'
})
</script>

<template>
  <section>
    <header class="arrival">
      <h1>Set up voice chat</h1>
      <p>Hear nearby players in Among Us without Discord or a mute bot.</p>
    </header>

    <div class="pc-rows">
      <div class="pc-row">
        <div class="text">
          <div class="pc-name">Platform</div>
          <div v-if="platform === 'desktop'" class="pc-hint">Windows, Linux (Proton) or macOS (Wine/CrossOver).</div>
          <div v-else class="pc-hint">On Android, launch Among Us through Starlight.</div>
        </div>
        <PanelSegmented v-model="platform" class="choice" :options="platforms" label="Platform" />
      </div>
      <div class="pc-row">
        <div class="text">
          <div class="pc-name">Host version</div>
          <div class="pc-hint">Choose the same version as your host. Hosting? Use the latest release.</div>
        </div>
        <PanelSelector v-model="tag" class="choice" :options="versionOptions" label="host version" />
      </div>
      <div v-if="download" class="pc-row">
        <div class="text">
          <div class="pc-name">{{ fileName }}</div>
          <div class="pc-hint">
            Plugin only. BepInEx is separate.
            <a :href="release.page">Release notes</a>
          </div>
        </div>
        <a class="download choice" :href="download" @click="downloadStarted = true">
          <svg viewBox="0 0 20 20" aria-hidden="true">
            <path v-if="downloadStarted" d="m3 10 4.5 4.5L17 5" />
            <path v-else d="M10 3v10M5.5 8.5 10 13l4.5-4.5M4 16.5h12" />
          </svg>
          Download {{ tag }}
        </a>
      </div>
      <div v-else class="pc-row">
        <div class="text">
          <div class="pc-name">Perfect Comms {{ tag }}</div>
          <div v-if="release.starlight" class="pc-hint">
            Select {{ tag }} in the app.
            <a :href="withBase('/install#android-on-starlight')">Setup guide</a>
          </div>
          <div v-else class="pc-hint">Check availability in <a href="https://allofus.dev/starlight/#download">Starlight</a>. No separate DLL needed.</div>
        </div>
        <a v-if="release.starlight" class="download choice" href="starlight://mods/com.edgetel.perfectcomms">Open in Starlight</a>
        <a v-else class="download choice" :href="withBase('/install#android-on-starlight')">Starlight setup guide</a>
      </div>
    </div>

    <div class="checklist">
      <h2>Setup checklist</h2>
      <span class="progress" role="status">{{ completed }} of {{ steps.length }} complete</span>
    </div>
    <div class="pc-rows">
      <template v-if="platform === 'desktop'">
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.bepinex" aria-label="BepInEx 6 done" @click="toggle('bepinex')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">BepInEx 6</div>
            <div class="pc-hint">Look for a <code>BepInEx</code> folder next to <code>Among Us.exe</code>. On Steam, right-click Among Us and choose Manage &gt; Browse local files.</div>
          </div>
          <PanelSegmented v-model="bepinex" class="control choice" :options="[...bepinexChoices]" label="BepInEx folder" />
          <div class="detail">
            <p v-if="bepinex === 'have'">If the folder is there, keep it. Don’t install a second copy.</p>
            <ol v-else>
              <li>Download <b>BepInEx 6 Unity IL2CPP</b> from the <a href="https://builds.bepinex.dev/projects/bepinex_be">official build page</a>. Choose <code>Unity.IL2CPP-win-x64</code>; Windows x86 is not supported.</li>
              <li>Extract it into the folder with <code>Among Us.exe</code>.</li>
              <li>Launch the game once to finish setup, then close it.</li>
            </ol>
          </div>
        </div>
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.folder" aria-label="Plugins folder done" @click="toggle('folder')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">Plugins folder</div>
            <div class="pc-hint">Close Among Us. Put <code>PerfectComms.dll</code> directly in this folder, not a subfolder; replace an older copy.</div>
          </div>
          <span class="path control">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M1.5 4.5v8h13v-6.5h-6.5l-1.5-1.5z" /></svg>
            BepInEx/plugins
          </span>
        </div>
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.antivirus" aria-label="Antivirus check done" @click="toggle('antivirus')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">Antivirus</div>
            <div class="pc-hint">On Windows, antivirus can block <code>PerfectCommsAudio.exe</code>, the voice helper inside the DLL.</div>
          </div>
          <button type="button" class="expand control" :aria-expanded="antivirusOpen" aria-controls="antivirus-fix" @click="antivirusOpen = !antivirusOpen">
            Fix
            <svg viewBox="0 0 14 14" aria-hidden="true"><path d="M3 5l4 4 4-4" /></svg>
          </button>
          <div id="antivirus-fix" class="detail fold" :class="{ open: antivirusOpen }" :inert="!antivirusOpen">
            <div>
              <ol>
                <li>Open <b>Windows Security</b>, <b>Virus &amp; threat protection</b>, <b>Protection history</b>.</li>
                <li>Open the entry for <code>PerfectCommsAudio.exe</code> and choose <b>Actions</b>, <b>Restore</b> or <b>Allow on device</b>.</li>
                <li>Back in the game, press <b>Retry</b> on the card or at the top of Voice settings (<kbd>F10</kbd>).</li>
              </ol>
              <a :href="withBase('/troubleshooting#antivirus-blocks-voice-chat')">Other antivirus software and exclusions</a>
            </div>
          </div>
        </div>
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.game" aria-label="Game check done" @click="toggle('game')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">Start Among Us</div>
            <div class="pc-hint">First-time setup opens on its own: microphone, controls, HUD. Afterwards <kbd>F10</kbd> opens Voice settings.</div>
          </div>
        </div>
      </template>
      <template v-else>
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.starlight" aria-label="Starlight setup done" @click="toggle('starlight')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">Perfect Comms in Starlight</div>
            <div class="pc-hint">Check that Starlight offers Perfect Comms {{ tag }} for your lobby. Select it in the app and launch Among Us.</div>
          </div>
        </div>
        <div class="pc-row step">
          <button type="button" class="tick" :aria-pressed="done.mic" aria-label="Microphone permission done" @click="toggle('mic')">
            <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </button>
          <div class="text">
            <div class="pc-name">Microphone permission</div>
            <div class="pc-hint">Allow it when Starlight asks. Without it you hear others, but your mic stays off.</div>
          </div>
        </div>
      </template>
      <Transition name="ready">
        <div v-if="ready" class="pc-row ready">
          <span class="ready-mark" aria-hidden="true">
            <svg viewBox="0 0 16 16"><path d="M3 8.5 6.2 11.5 13 4.5" /></svg>
          </span>
          <div class="text">
            <div class="pc-name">Ready to join</div>
            <div v-if="platform === 'android'" class="pc-hint">Join your host’s lobby. Open Options &gt; Voice settings to adjust your audio.</div>
            <div v-else class="pc-hint">Open Among Us and join your host’s lobby. F10 opens Voice settings any time.</div>
          </div>
        </div>
      </Transition>
    </div>

    <p class="more">
      <a :href="withBase('/install')">Full install guide</a>
      <a :href="withBase('/troubleshooting')">Fix problems</a>
      <a :href="withBase('/host')">Host settings</a>
    </p>
  </section>
</template>

<style scoped>
.checklist {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px 20px;
  justify-content: space-between;
}

.arrival {
  margin-bottom: 24px;
}

h1,
h2 {
  margin: 0;
  font-weight: 600;
  overflow-wrap: anywhere;
}

h1 {
  font-size: 36px;
  line-height: 1.1;
  letter-spacing: -0.02em;
}

.arrival p {
  margin: 8px 0 0;
  color: var(--pc-text-2);
  font-size: 17px;
  line-height: 1.55;
  overflow-wrap: anywhere;
}

.detail a,
.pc-hint a {
  color: var(--pc-accent);
  text-decoration: underline;
  text-decoration-color: var(--pc-text-3);
  text-underline-offset: 3px;
}

.pc-hint a {
  white-space: nowrap;
}

.choice {
  width: 244px;
}

.download {
  display: inline-flex;
  justify-content: center;
  align-items: center;
  gap: 10px;
  min-height: 44px;
  padding: 8px 14px;
  border-radius: 5px;
  background: var(--pc-accent);
  color: var(--pc-ink);
  font-size: 17px;
  font-weight: 700;
  text-decoration: none;
  transition: background-color 140ms ease, transform 100ms ease;
}

.download svg {
  width: 19px;
  height: 19px;
  fill: none;
  stroke: currentColor;
  stroke-width: 2;
  stroke-linecap: round;
  stroke-linejoin: round;
}

.download:active {
  transform: scale(0.98);
  background: var(--pc-accent-pressed);
}

.checklist {
  margin: 36px 0 12px;
}

h2 {
  font-size: 23px;
}

.progress {
  font-variant-numeric: tabular-nums;
  color: var(--pc-text-2);
}

.step {
  grid-template-columns: 28px minmax(0, 1fr) auto;
}

.text {
  min-width: 0;
}

.control {
  justify-self: end;
}

.detail {
  grid-column: 2 / -1;
  font-size: 16px;
  color: var(--pc-text-2);
}

.detail p {
  margin: 0;
}

.detail ol {
  margin: 0;
  padding-left: 20px;
  list-style: decimal;
  line-height: 1.7;
}

.detail b {
  font-weight: 600;
  color: var(--pc-text);
}

.fold {
  display: grid;
  grid-template-rows: 0fr;
  margin-top: -12px;
  transition:
    grid-template-rows 220ms var(--pc-ease-out),
    margin-top 220ms var(--pc-ease-out);
}

.fold > div {
  overflow: hidden;
}

.fold.open {
  grid-template-rows: 1fr;
  margin-top: 0;
}

.fold a {
  display: inline-block;
  margin: 6px 0 2px;
}

code {
  padding: 1px 5px;
  border-radius: 4px;
  background: var(--pc-raised);
  color: var(--pc-text);
  font-family: var(--pc-mono);
  font-size: 0.88em;
}

.tick {
  display: flex;
  align-items: center;
  justify-content: center;
  align-self: start;
  width: 24px;
  height: 24px;
  margin-top: 2px;
  padding: 0;
  border: 1.5px solid var(--pc-track);
  border-radius: 6px;
  background: transparent;
  cursor: pointer;
  transition:
    background-color 160ms ease,
    border-color 160ms ease,
    transform 100ms ease;
}

.tick:active {
  transform: scale(0.9);
}

.tick svg {
  width: 14px;
  height: 14px;
  fill: none;
  stroke: var(--pc-ink);
  stroke-width: 2.6;
  stroke-linecap: round;
  stroke-linejoin: round;
  stroke-dasharray: 20;
  stroke-dashoffset: 20;
  transition: stroke-dashoffset 200ms var(--pc-ease-out);
}

.tick[aria-pressed='true'] {
  border-color: var(--pc-accent);
  background: var(--pc-accent);
}

.tick[aria-pressed='true'] svg {
  stroke-dashoffset: 0;
}

.expand {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  height: 38px;
  padding: 0 14px;
  border: 0;
  border-radius: 4px;
  background: var(--pc-raised);
  color: var(--pc-text);
  font: inherit;
  font-size: 15px;
  font-weight: 500;
  cursor: pointer;
  transition:
    background-color 140ms ease,
    transform 100ms ease;
}

.expand:active {
  transform: scale(0.97);
}

.expand svg {
  width: 14px;
  height: 14px;
  fill: none;
  stroke: currentColor;
  stroke-width: 2;
  stroke-linecap: round;
  stroke-linejoin: round;
  transition: transform 200ms var(--pc-ease-out);
}

.expand[aria-expanded='true'] svg {
  transform: rotate(180deg);
}

.more {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 24px;
  margin: 24px 2px 0;
  font-size: 15px;
}

.more a {
  color: var(--pc-text-2);
  font-weight: 500;
  text-decoration: none;
  transition: color 140ms ease;
}

.path {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  font-family: var(--pc-mono);
  font-size: 14px;
  color: var(--pc-text);
}

.path svg {
  width: 16px;
  height: 16px;
  fill: none;
  stroke: var(--pc-text-3);
  stroke-width: 1.5;
  stroke-linejoin: round;
}

.ready {
  grid-template-columns: 28px minmax(0, 1fr);
}

.ready .pc-name {
  color: var(--pc-accent);
  font-weight: 600;
}

.ready-mark {
  display: flex;
  align-items: center;
  justify-content: center;
  align-self: start;
  width: 24px;
  height: 24px;
  margin-top: 2px;
  border-radius: 50%;
  background: var(--pc-accent);
}

.ready-mark svg {
  width: 14px;
  height: 14px;
  fill: none;
  stroke: var(--pc-ink);
  stroke-width: 2.6;
  stroke-linecap: round;
  stroke-linejoin: round;
}

.ready-enter-active {
  transition:
    opacity 240ms var(--pc-ease-out),
    transform 240ms var(--pc-ease-out);
}

.ready-leave-active {
  transition: opacity 120ms ease;
}

.ready-enter-from {
  opacity: 0;
  transform: translateY(8px);
}

.ready-leave-to {
  opacity: 0;
}

@media (hover: hover) and (pointer: fine) {
  .download:hover {
    background: var(--pc-accent-hover);
  }

  .tick:hover {
    border-color: var(--pc-text-3);
  }

  .tick[aria-pressed='true']:hover {
    border-color: var(--pc-accent);
  }

  .expand:hover {
    background: var(--pc-active);
  }

  .more a:hover {
    color: var(--pc-text);
  }
}

@media (max-width: 899px) {
  h1 {
    font-size: 28px;
  }

  .arrival p {
    font-size: 16px;
  }

  .step,
  .ready {
    grid-template-columns: 24px minmax(0, 1fr);
    gap: 8px 12px;
  }

  .control {
    grid-column: 2;
    justify-self: start;
  }
}

@media (max-width: 639px) {
  .pc-row:not(.step, .ready) {
    grid-template-columns: minmax(0, 1fr);
  }

  .choice {
    width: 100%;
  }
}
</style>
