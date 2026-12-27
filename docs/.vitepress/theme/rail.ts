export const REPO = 'https://github.com/artriy/Perfect-Comms'

export interface RailLink {
  text: string
  link: string
  icon?: string
  children?: RailLink[]
}

export interface RailGroup {
  label: string
  key?: string
  items: RailLink[]
}

export const RAIL: RailGroup[] = [
  {
    label: 'Get started',
    items: [
      { text: 'Quick setup', link: '/', icon: 'M3 12v1m4-5v9m5-14v18m5-14v10m4-6v2' },
      { text: 'Install guide', link: '/install', icon: 'M12 3v12m-5-5 5 5 5-5M4 15v5h16v-5' },
      { text: 'Fix problems', link: '/troubleshooting', icon: 'M15 3a6 6 0 0 0-6 8l-6 6a2.8 2.8 0 0 0 4 4l6-6a6 6 0 0 0 8-7l-4 4-4-1-1-4 4-4Z' },
    ],
  },
  {
    label: 'In game',
    key: 'F10',
    items: [
      { text: 'Player guide', link: '/guide', icon: 'M3 15v-3a9 9 0 0 1 18 0v3M3 13h4v7H5a2 2 0 0 1-2-2zm18 0h-4v7h2a2 2 0 0 0 2-2z' },
      { text: 'Voice settings', link: '/settings', icon: 'M9 6a3 3 0 0 1 6 0v6a3 3 0 0 1-6 0zM5 10v2a7 7 0 0 0 14 0v-2m-7 9v3m-3 0h6' },
      { text: 'OBS', link: '/obs', icon: 'M4 5h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zm12 5 6-3v10l-6-3' },
    ],
  },
  {
    label: 'Lobby-wide',
    key: 'F11',
    items: [{ text: 'Host settings', link: '/host', icon: 'M5 3v8m0 5v5m7-18v2m0 5v11m7-18v10m0 5v3M2 13h6m1-6h6m1 9h6' }],
  },
  {
    label: 'Reference',
    items: [
      { text: 'Compatibility', link: '/compatibility', icon: 'M8 9V3m8 6V3M4 9h16m-2 0v3a6 6 0 0 1-12 0V9m6 9v4' },
      { text: 'Privacy', link: '/privacy', icon: 'M12 2 4 5v6c0 5 4 9 8 11 4-2 8-6 8-11V5zM9 12l2 2 4-5' },
      { text: 'External Voice API', link: '/voice-status', icon: 'M2 12h3l3-7 4 14 4-14 3 7h3' },
      {
        text: 'Mod API',
        link: '/api/',
        icon: 'm7 7-5 5 5 5m10-10 5 5-5 5M14 4l-4 16',
        children: [
          { text: 'Examples', link: '/api/examples' },
          { text: 'Gate, muffle & traits', link: '/api/gate' },
          { text: 'Channels', link: '/api/channels' },
          { text: 'Listener origin & filter', link: '/api/listener-origin' },
          { text: 'Overlay privacy', link: '/api/overlay-privacy' },
          { text: 'Host options & tabs', link: '/api/host-options' },
          { text: 'API reference', link: '/api/reference' },
        ],
      },
    ],
  },
]

export const pageOf = (link: string) => (link.endsWith('/') ? `${link.slice(1)}index.md` : `${link.slice(1)}.md`)

export const RAIL_ORDER: RailLink[] = RAIL.flatMap((group) => group.items.flatMap((item) => [item, ...(item.children ?? [])]))
