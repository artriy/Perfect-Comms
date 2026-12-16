import type { Theme } from 'vitepress'
import DefaultTheme from 'vitepress/theme-without-fonts'
import '@fontsource-variable/space-grotesk'
import './style.css'
import PanelLayout from './components/PanelLayout.vue'
import QuickSetup from './components/QuickSetup.vue'
import HostProximity from './components/HostProximity.vue'
import HudStatus from './components/HudStatus.vue'

export default {
  extends: DefaultTheme,
  Layout: PanelLayout,
  enhanceApp({ app }) {
    app.component('QuickSetup', QuickSetup)
    app.component('HostProximity', HostProximity)
    app.component('HudStatus', HudStatus)
  },
} satisfies Theme
