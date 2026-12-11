from __future__ import annotations

import logging
import time
from contextlib import asynccontextmanager

from fastapi import FastAPI, Path as ApiPath, Query as ApiQuery, Request
from fastapi.encoders import jsonable_encoder
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse, Response

from brain_service import API_VERSION, SERVICE_VERSION
from brain_service.config import ServiceConfig, load_service_config
from brain_service.errors import ServiceError
from brain_service.runtime import BrainRuntime
from brain_service.schemas import CalibratedOdour, CompartmentWeightsResponse, PlasticWeights, PlasticWeightsImportResponse, ResetRequest, RewardRequest, RewardResponse, BatchReadoutRequest, BatchReadoutResponse, BrainInfoResponse, CreateSessionRequest, HopsRequest, HopsResponse, MushroomBodyChannelsResponse, MushroomBodyDomainResponse, MushroomBodyOdoursResponse, ServiceLimitsInfo, CreateSessionResponse, ErrorEnvelope, LiveResponse, NeuronDiagnosticResponse, ReadyResponse, ResetResponse, SessionResponse, SessionLayoutResponse, SessionRootsResponse, StateResponse, StepRequest, StepResponse
from brain_service.sessions import SessionManager


LOG = logging.getLogger("flytrader.brain_service")


def create_app(*, config: ServiceConfig | None = None, runtime: BrainRuntime | None = None) -> FastAPI:
    service_config = load_service_config() if config is None else config
    active_runtime = BrainRuntime(service_config) if runtime is None else runtime
    manager = SessionManager(active_runtime, service_config)

    @asynccontextmanager
    async def lifespan(app: FastAPI):
        active_runtime.start()
        app.state.runtime, app.state.sessions = active_runtime, manager
        yield
        manager.close(); active_runtime.close()

    app = FastAPI(title="FlyTrader Brain Service", version=SERVICE_VERSION, lifespan=lifespan)

    @app.exception_handler(ServiceError)
    async def service_error(_: Request, exc: ServiceError) -> JSONResponse:
        return JSONResponse(exc.body(), status_code=exc.status_code)

    @app.exception_handler(RequestValidationError)
    async def validation_error(_: Request, exc: RequestValidationError) -> JSONResponse:
        return JSONResponse({"error": {"code": "INVALID_CONFIGURATION", "message": "Request validation failed.", "details": {"validation": jsonable_encoder(exc.errors())}}}, status_code=422)

    @app.exception_handler(Exception)
    async def internal_error(_: Request, exc: Exception) -> JSONResponse:
        LOG.exception("brain service internal error")
        return JSONResponse({"error": {"code": "INTERNAL_ERROR", "message": "An internal service error occurred.", "details": {}}}, status_code=500)

    @app.get("/health/live", response_model=LiveResponse)
    def live() -> LiveResponse:
        return {"status": "live", "service_version": SERVICE_VERSION}

    @app.get("/health/ready", response_model=ReadyResponse, responses={503: {"model": ReadyResponse}})
    def ready() -> JSONResponse:
        info = {**active_runtime.ready_info(), "service_version": SERVICE_VERSION}
        return JSONResponse(info, status_code=200 if active_runtime.status == "ready" else 503)

    @app.get("/api/v1/brain/info", response_model=BrainInfoResponse, responses={503: {"model": ErrorEnvelope}})
    def info() -> BrainInfoResponse:
        active_runtime.require_ready(); metadata = active_runtime.graph_metadata or {}; phase4 = active_runtime.phase4_config or {}
        return {"api_version": API_VERSION, "service_version": SERVICE_VERSION, "source_biology": {"dataset": metadata.get("dataset"), "canonical_neuron_count": 139255, "source_edge_rows": metadata["source_statistics"]["retained_edges"], "represented_synapses": metadata["source_statistics"]["retained_synapses"], "csr_pair_count": metadata["csr_pair_count"], "graph_format": metadata.get("format")}, "model_configuration": {"model": phase4.get("format"), "dt_ms": phase4.get("lif", {}).get("dt_ms"), "weight_transform": phase4.get("weights", {}).get("transform"), "available_transmitter_modes": ["unsigned", "transmitter"], "supported_execution_modes": ["reference", "whole", "mushroom_body"], "external_stimulus_note": "External current is an experimental model input, not a measured biological sensory signal."}, "service_limits": {key: getattr(service_config, key) for key in ServiceLimitsInfo.model_fields}}

    @app.get("/api/v1/brain/domains/mushroom_body", response_model=MushroomBodyDomainResponse, responses={503: {"model": ErrorEnvelope}})
    def mushroom_body_domain() -> MushroomBodyDomainResponse:
        """Domain metadata: counts and the compartment table (prepares the domain on first use)."""
        built = active_runtime.mushroom_body().mushroom_body
        memory = active_runtime.preparation_memory.get("mushroom_body", {})
        mbons: dict[str, set[int]] = {}
        for post, name in zip(built.kc_mbon_post_local.tolist(), built.kc_mbon_compartment.tolist()):
            mbons.setdefault(str(name), set()).add(int(built.root_ids[post]))
        compartments = [{**item, "mbon_root_ids": sorted(mbons.get(item["compartment"], ()))} for item in built.compartments]
        return {"domain": "mushroom_body", "rule_version": built.summary["rule_version"], "required_transmitter_mode": "transmitter", "summary": built.summary, "compartments": compartments, "preparation_seconds": built.timings["total_seconds"], "preflight_required_bytes": built.resource_estimate.required_bytes, **memory, "note": "Structural metadata from FlyWire v783 annotations and connectivity; compartments are derived from DAN->MBON synapses (learning spec section 5)."}

    @app.get("/api/v1/brain/domains/mushroom_body/odours", response_model=MushroomBodyOdoursResponse, responses={409: {"model": ErrorEnvelope}, 503: {"model": ErrorEnvelope}})
    def mushroom_body_odours() -> MushroomBodyOdoursResponse:
        """Read-only calibrated odour channels (sprint L2 artifact), served only when it matches the prepared domain."""
        prepared, artifact, fingerprint = active_runtime.mushroom_body_calibration()
        selected = artifact["selected"]
        fields = CalibratedOdour.model_fields
        return {"domain": "mushroom_body", "rule_version": prepared.mushroom_body.summary["rule_version"], "domain_fingerprint": fingerprint,
                "calibration_artifact": "modules/learning/config/mb-calibration-v1.json", "drive_ms": selected["drive_ms"], "drive_steps": selected["drive_steps"],
                "settle_steps": selected["settle_steps"], "mean_jaccard": selected["mean_jaccard"], "max_jaccard": selected["max_jaccard"],
                "odour_count": len(artifact["odours"]), "odours": [{key: odour[key] for key in fields} for odour in artifact["odours"]],
                "note": "Calibrated odour channels: fixed combinations of 4-8 glomeruli (owner decision 12), not real odours. Values come from a calibration of a simplified model on structural connectivity (learning spec 9.4)."}

    @app.get("/api/v1/brain/domains/mushroom_body/channels", response_model=MushroomBodyChannelsResponse, responses={503: {"model": ErrorEnvelope}})
    def mushroom_body_channels() -> MushroomBodyChannelsResponse:
        """Read-only glomerulus ("odour") channels of the mushroom_body domain, in the spec order."""
        built = active_runtime.mushroom_body().mushroom_body
        return {"domain": "mushroom_body", "rule_version": built.summary["rule_version"], "order": "pn_kc_synapses descending, then glomerulus name", "channel_count": len(built.channels), "channels": built.channels, "note": "A channel is one glomerulus (its uniglomerular cholinergic projection neurons), not an odour."}

    @app.post("/api/v1/brain/sessions", status_code=201, response_model=CreateSessionResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}, 429: {"model": ErrorEnvelope}, 503: {"model": ErrorEnvelope}})
    def create_session(request: CreateSessionRequest) -> CreateSessionResponse:
        session = manager.create(request.execution_mode, request.transmitter_mode, request.plasticity)
        identity = {"neural_format": session.domain.phase4_config["format"], "neural_version": session.domain.phase4_config["version"], "transmitter_mode": request.transmitter_mode, "execution_mode": session.domain.mode}
        return {"api_version": API_VERSION, "session_id": session.session_id, "status": "ready", "execution_mode": session.domain.mode, "neuron_count": int(session.domain.root_ids.size), "transmitter_mode": request.transmitter_mode, "resolved_configuration": identity, "plasticity": session.plasticity is not None}

    @app.get("/api/v1/brain/sessions/{session_id}", response_model=SessionResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def get_session(session_id: str) -> SessionResponse:
        session = manager.get(session_id)
        return {"session_id": session.session_id, "status": session.safety_status, "execution_mode": session.domain.mode, "simulation_step": session.state.step, "neuron_count": int(session.domain.root_ids.size), "resolved_configuration": {"neural_format": session.domain.phase4_config["format"], "neural_version": session.domain.phase4_config["version"], "transmitter_mode": session.domain.phase4_config["transmitter"]["mode"], "execution_mode": session.domain.mode}, "plasticity": session.plasticity is not None}

    @app.delete("/api/v1/brain/sessions/{session_id}", status_code=204, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def delete_session(session_id: str) -> Response:
        manager.delete(session_id); return Response(status_code=204)

    @app.post("/api/v1/brain/sessions/{session_id}/reset", response_model=ResetResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def reset(session_id: str, request: ResetRequest | None = None) -> ResetResponse:
        started = time.perf_counter(); session = manager.reset(session_id, request.reset_weights if request is not None else False)
        return {"session_id": session.session_id, "status": "reset", "simulation_step": 0, "reset_wall_seconds": time.perf_counter() - started}

    # exclude_none keeps responses without "record" byte-identical to the
    # pre-recording contract (no "recording": null) and drops unrequested fields.
    @app.post("/api/v1/brain/sessions/{session_id}/step", response_model=StepResponse, response_model_exclude_none=True, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}, 429: {"model": ErrorEnvelope}})
    def step(session_id: str, request: StepRequest) -> StepResponse:
        max_events = min(request.max_returned_events or service_config.max_returned_events, service_config.max_returned_events)
        response = manager.step(session_id, request.steps, [(entry.root_id, entry.amplitude) for entry in request.stimulus], max_events, request.record)
        response["api_version"] = API_VERSION
        return response

    @app.post("/api/v1/brain/sessions/{session_id}/reward", response_model=RewardResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def reward(session_id: str, request: RewardRequest) -> RewardResponse:
        """Applies one reward to a plastic session (learning spec 6.3-6.4): per-compartment dopamine, depression of the eligible KC->MBON pairs."""
        return manager.reward(session_id, request.value, request.compartments)

    @app.get("/api/v1/brain/sessions/{session_id}/plastic-weights", response_model=PlasticWeights, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def get_plastic_weights(session_id: str) -> PlasticWeights:
        """Exports the plastic weights (float32, base64) with checksum, domain/calibration fingerprints, rule parameters and counters."""
        return manager.export_weights(session_id)

    @app.get("/api/v1/brain/sessions/{session_id}/plastic-weights/compartments", response_model=CompartmentWeightsResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}})
    def get_compartment_weights(session_id: str) -> CompartmentWeightsResponse:
        """Read-only w/w0 summary (mean, min, pairs below w0) per compartment of a plastic session (task 0011 L4 viewer overlay)."""
        return manager.compartment_weights(session_id)

    @app.put("/api/v1/brain/sessions/{session_id}/plastic-weights", response_model=PlasticWeightsImportResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def put_plastic_weights(session_id: str, request: PlasticWeights) -> PlasticWeightsImportResponse:
        """Imports exported weights; every fingerprint, the checksum and the [0, w0] bounds are checked."""
        return manager.import_weights(session_id, request.model_dump())

    @app.post("/api/v1/brain/sessions/{session_id}/reset-weights", response_model=PlasticWeightsImportResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def reset_weights(session_id: str) -> PlasticWeightsImportResponse:
        """Sets every plastic weight to w0; the dynamic state and the traces are not touched."""
        return manager.reset_weights(session_id)

    @app.get("/api/v1/brain/sessions/{session_id}/state", response_model=StateResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def state(session_id: str) -> StateResponse:
        return manager.read_snapshot(session_id)

    @app.get("/api/v1/brain/sessions/{session_id}/roots", response_model=SessionRootsResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def roots(
        session_id: str,
        offset: int = ApiQuery(default=0, ge=0),
        limit: int = ApiQuery(default=64, ge=1, le=256),
    ) -> SessionRootsResponse:
        return manager.read_root_page(session_id, offset, limit)

    @app.get("/api/v1/brain/sessions/{session_id}/layout", response_model=SessionLayoutResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}, 503: {"model": ErrorEnvelope}})
    def layout(
        session_id: str,
        offset: int = ApiQuery(default=0, ge=0),
        limit: int = ApiQuery(default=min(1024, service_config.max_layout_page), ge=1, le=service_config.max_layout_page),
    ) -> SessionLayoutResponse:
        return manager.read_layout_page(session_id, offset, limit)

    @app.post("/api/v1/brain/sessions/{session_id}/readout", response_model=BatchReadoutResponse, responses={404: {"model": ErrorEnvelope}, 409: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}, 429: {"model": ErrorEnvelope}})
    def readout(session_id: str, request: BatchReadoutRequest) -> BatchReadoutResponse:
        return manager.read_batch_readout(session_id, request.root_ids)

    @app.post("/api/v1/brain/sessions/{session_id}/hops", response_model=HopsResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}, 429: {"model": ErrorEnvelope}})
    def hops(session_id: str, request: HopsRequest) -> HopsResponse:
        return manager.read_hops(session_id, request.source_root_ids, request.max_hops)

    @app.get("/api/v1/brain/sessions/{session_id}/neurons/{root_id}", response_model=NeuronDiagnosticResponse, responses={404: {"model": ErrorEnvelope}, 422: {"model": ErrorEnvelope}})
    def neuron(session_id: str, root_id: int = ApiPath(ge=0, le=9_223_372_036_854_775_807)) -> NeuronDiagnosticResponse:
        return manager.read_snapshot(session_id, root_id)

    return app
