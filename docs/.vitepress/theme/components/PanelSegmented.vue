<script setup lang="ts" generic="T extends string | boolean">
defineProps<{ options: { value: T; label: string }[]; label: string }>()
const model = defineModel<T>({ required: true })
</script>

<template>
  <div class="segmented" role="group" :aria-label="label">
    <button
      v-for="option in options"
      :key="option.label"
      type="button"
      :aria-pressed="model === option.value"
      @click="model = option.value"
    >
      {{ option.label }}
    </button>
  </div>
</template>

<style scoped>
.segmented {
  display: inline-flex;
  justify-self: end;
  max-width: 100%;
  gap: 2px;
  padding: 3px;
  border-radius: 5px;
  background: var(--pc-raised);
}

button {
  flex: 1 1 0;
  min-width: 54px;
  min-height: 36px;
  padding: 6px 12px;
  border-radius: 3px;
  color: var(--pc-text-2);
  font: inherit;
  font-size: 16px;
  line-height: 1.25;
  cursor: pointer;
  transition: transform 100ms ease;
}

button[aria-pressed='true'] {
  background: var(--pc-accent);
  color: var(--pc-ink);
  font-weight: 700;
}

button:active {
  transform: scale(0.97);
}

button:focus-visible {
  outline-offset: 1px;
}

@media (hover: hover) and (pointer: fine) {
  button[aria-pressed='false']:hover {
    background: var(--pc-active);
    color: var(--pc-text);
  }
}

@media (max-width: 639px) {
  button {
    min-height: 40px;
    padding-inline: 8px;
  }
}
</style>
