import { defineLoader } from 'vitepress'

export interface Release {
  tag: string
  date: string
  page: string
  desktop: string | null
  starlight: boolean
}

interface GitHubAsset {
  name: string
  browser_download_url: string
}

interface GitHubRelease {
  tag_name: string
  published_at: string
  html_url: string
  draft: boolean
  prerelease: boolean
  assets: GitHubAsset[]
}

declare const data: Release[]
export { data }

const api = 'https://api.github.com/repos/artriy/Perfect-Comms/releases'

async function starlightVersions(): Promise<Set<string>> {
  const versions = new Set<string>()
  try {
    const response = await fetch('https://starlight.allofus.dev/api/v3/mods/com.edgetel.perfectcomms/versions', {
      signal: AbortSignal.timeout(5000),
    })
    if (response.status === 404) return versions
    if (!response.ok) throw new Error(`Starlight catalog returned ${response.status}`)
    for (const entry of await response.json()) {
      if (typeof entry.version === 'string' && entry.supported_platforms?.includes('android_arm64')) {
        versions.add(entry.version.replace(/^v/, ''))
      }
    }
  } catch (error) {
    console.warn('Starlight catalog unavailable, linking to the Android setup guide instead.', error)
  }
  return versions
}

export default defineLoader({
  async load(): Promise<Release[]> {
    const headers: Record<string, string> = { Accept: 'application/vnd.github+json', 'User-Agent': 'perfect-comms-docs' }
    if (process.env.GITHUB_TOKEN) headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`
    const releases: GitHubRelease[] = []
    for (let page = 1; ; page++) {
      const response = await fetch(`${api}?per_page=100&page=${page}`, { headers })
      if (!response.ok) throw new Error(`GitHub releases request failed: ${response.status} ${response.statusText}`)
      const batch = (await response.json()) as GitHubRelease[]
      releases.push(...batch)
      if (batch.length < 100) break
    }
    const android = await starlightVersions()
    return releases
      .filter((release) => !release.draft && !release.prerelease)
      .map((release) => ({
        tag: release.tag_name,
        date: release.published_at,
        page: release.html_url,
        starlight: android.has(release.tag_name.replace(/^v/, '')),
        desktop: release.assets.find((file) => file.name === 'PerfectComms.dll')?.browser_download_url ?? null,
      }))
      .filter((release) => release.desktop)
  },
})
