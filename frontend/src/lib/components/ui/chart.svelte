<script lang="ts">
	import { theme } from '$lib/stores/theme.svelte';
	import {
		Chart,
		BarController,
		BarElement,
		LineController,
		LineElement,
		PointElement,
		CategoryScale,
		LinearScale,
		Tooltip,
		Legend,
		Filler,
		type ChartConfiguration
	} from 'chart.js';

	Chart.register(BarController, BarElement, LineController, LineElement, PointElement, CategoryScale, LinearScale, Tooltip, Legend, Filler);

	let { config, height = 260, label }: { config: ChartConfiguration; height?: number; label: string } = $props();

	let canvas: HTMLCanvasElement;
	let chart: Chart | null = null;

	$effect(() => {
		const cfg = $state.snapshot(config) as ChartConfiguration;
		const dark = theme.current === 'dark';
		Chart.defaults.color = dark ? '#a9b8b0' : '#52514e';
		Chart.defaults.borderColor = dark ? 'rgba(255,255,255,0.08)' : 'rgba(0,0,0,0.08)';
		// Grid lines and axis labels are made for a white page; soften them on the dark one.
		if (dark) {
			for (const scale of Object.values((cfg.options?.scales ?? {}) as Record<string, { grid?: { color?: unknown }; ticks?: { color?: unknown } }>)) {
				if (scale?.grid?.color) scale.grid.color = 'rgba(255,255,255,0.07)';
				if (scale?.ticks?.color) scale.ticks.color = '#a9b8b0';
			}
		}
		chart?.destroy();
		chart = new Chart(canvas, {
			...cfg,
			options: {
				responsive: true,
				maintainAspectRatio: false,
				animation: false,
				interaction: { mode: 'index', intersect: false },
				...cfg.options,
				plugins: {
					legend: { position: 'top', align: 'end', labels: { boxWidth: 10, boxHeight: 10, color: dark ? '#a9b8b0' : '#52514e', font: { size: 11 } } },
					tooltip: { backgroundColor: '#0b0b0b', padding: 8, titleFont: { size: 11 }, bodyFont: { size: 12 } },
					...cfg.options?.plugins
				}
			}
		});
		return () => {
			chart?.destroy();
			chart = null;
		};
	});
</script>

<div style="height: {height}px" class="relative">
	<canvas bind:this={canvas} aria-label={label}>{label}</canvas>
</div>
