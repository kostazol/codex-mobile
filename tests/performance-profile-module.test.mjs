import test from 'node:test';
import assert from 'node:assert/strict';
import { collectedApplicationProfiles } from '../scripts/android-performance.mjs';
const startup = { name: 'startup/ConversationProfile_startup-startup-prof.txt', text: 'HSPLdev/codex/mobile/MainActivity;->onCreate(Landroid/os/Bundle;)V\n' };
const reading = module => ({ name: 'reading/ConversationProfile_reading-baseline-prof.txt', text: `HLdev/codex/mobile/ChatTimelineKt;->History()V\nHSPLdev/codex/mobile/QueuePage;->write$Self$${module}(Ldev/codex/mobile/QueuePage;)V\n` });

test('collected application profiles retain real serializer descriptors for the shared main Kotlin module', () => {
  const result = collectedApplicationProfiles([startup, reading('codex_mobile')], 'codex_mobile');
  assert.equal(result.startupRules, 1); assert.equal(result.readingRules, 2);
  assert(result.baseline.includes('write$Self$codex_mobile('));
  assert(collectedApplicationProfiles([startup, reading('explicit_module')], 'explicit_module').baseline.includes('write$Self$explicit_module('));
});

test('collected application profiles reject variant-specific or mismatched Kotlin serializer modules without rewriting native rules', () => {
  for (const module of ['app_profile', 'app_preview', 'app_benchmark', 'app_release', 'different']) assert.throws(() => collectedApplicationProfiles([startup, reading(module)], 'codex_mobile'), /module/);
  assert.throws(() => collectedApplicationProfiles([startup, reading('codex_mobile')], '../unsafe'), /module/);
});
