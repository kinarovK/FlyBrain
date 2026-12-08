# Explore (BRAIN VIEW sandbox)

`config/exploration-presets-v1.json` holds the stimulus presets of the EXPLORE tab
in BRAIN VIEW (task 0011, sprint V4). They are **modelling choices** for watching
propagation, not biology and not part of any frozen contract:

- They run only in the sandbox's own brain session, which is deleted when the tab
  or the panel closes. Topo and Trader never read this file (`FlyBrain.Exploration`
  is not referenced by their projects) and keep their frozen stimulus contracts.
- Every request is validated against the service limits (`/brain/info`
  `service_limits`) before it is sent; a request over a limit is not sent and
  the limit is shown. Unsafe dynamics (`RUNAWAY_ACTIVITY`, `NUMERICAL_FAILURE`)
  are shown, never retried with raised limits.

Kinds: `single_root` (`root_id`), `topo_token` (`token`, channel roots from
`modules/topo/config/brain-channels.json`, read-only), `cell_type` (`cell_type`,
all roots of that type in the session domain), `glomerulus_channel` (`glomerulus`,
the projection neurons of one channel of the `mushroom_body` domain from
`GET /api/v1/brain/domains/mushroom_body/channels`; task 0011 L1). A preset may
name a `domain` that is selected with it. Timing: `repetitions` pulses of
`pulse_steps` steps at `amplitude` mV/ms, `gap_steps` between pulses, then
`settle_steps`. `defaults` sets the recording (every step in `reference`; in
`whole`, every 5 steps for the 20,000 most changed roots; in `mushroom_body`,
every 5 steps for all 5,837 roots) and the hop depth. `mushroom_body` sessions
always use transmitter mode (the service refuses unsigned).

"Strong propagation" was tuned on 2026-12-07 with the reference domain: 1-step
pulses reach only hop 1, a 50-step ORN_DA1 pulse reaches hops 0-3.

"Glomerulus channel" (2026-12-08) uses the learning spec's pilot values, 20 mV/ms
for 40 ms plus 50 ms settle. Kenyon cells need sustained input, and the L2
calibration will replace these values.
