"""Run locally: python -m uvicorn ml.intelligence_api:app --host 127.0.0.1 --port 8072."""
import threading
import logging
from datetime import date
from typing import Annotated, Literal
from fastapi import FastAPI, Request, HTTPException
from fastapi.responses import JSONResponse
from pydantic import BaseModel, ConfigDict, Field, FiniteFloat, StringConstraints
from ml.intelligence import PreparedPriceProvider, catalog, analyze, VERSION

Symbol=Annotated[str,StringConstraints(min_length=1,max_length=24,pattern=r"^[A-Za-z0-9._^=/-]+$")]
class AnalysisRequest(BaseModel):
    model_config=ConfigDict(extra="forbid")
    dataset: Literal["kaggle","synthetic"]="kaggle"
    symbols: list[Symbol] | None=Field(default=None,min_length=2,max_length=16)
    as_of: date | None=None
    lookback: int=Field(default=252,ge=126,le=5000)
    profile: Literal["conservative","balanced","growth","risk_adjusted","target"]="balanced"
    cap: FiniteFloat=Field(default=.4,gt=0,le=1)
    rf: FiniteFloat=Field(default=.03,ge=-.5,le=.5)
    capital: FiniteFloat=Field(default=10000,gt=0,le=1e12)
    risk_aversion: FiniteFloat=Field(default=10,ge=0,le=1000)
    max_volatility: FiniteFloat=Field(default=.2,gt=0,le=2)
    target_return: FiniteFloat | None=Field(default=None,ge=-1,le=2)
    current: dict[Symbol,FiniteFloat] | None=Field(default=None,max_length=16)
    forecast: bool=False
    explain_symbol: Symbol | None=None

def create_app(provider=None):
    provider=provider or PreparedPriceProvider()
    app=FastAPI(title="QuantDesk Portfolio Intelligence",version=VERSION,docs_url=None,redoc_url=None,openapi_url=None)
    lock=threading.Lock()
    @app.middleware("http")
    async def local_only(request:Request,call_next):
        if request.headers.get("host","").lower() not in ("127.0.0.1:8072","localhost:8072","testserver"):
            return JSONResponse({"detail":"Untrusted host."},403)
        if request.headers.get("origin"):
            return JSONResponse({"detail":"Use the authenticated QuantDesk API."},403)
        if request.method=="POST":
            try:
                if not 0<int(request.headers.get("content-length","0"))<=16384:
                    return JSONResponse({"detail":"Request size invalid."},413)
            except ValueError:
                return JSONResponse({"detail":"Invalid content length."},400)
        return await call_next(request)
    @app.get("/health")
    def health():
        return {"status":"ok","version":VERSION}
    @app.get("/catalog")
    def datasets():
        return catalog(provider)
    @app.post("/analyze")
    def compute(req:AnalysisRequest):
        if not lock.acquire(blocking=False):
            raise HTTPException(429,"Analysis engine busy; retry later.")
        try:
            return analyze(provider,**req.model_dump())
        except (ValueError, OSError, KeyError) as exc:
            if isinstance(exc,OSError):
                raise HTTPException(422,"Prepared dataset is unavailable.") from None
            raise HTTPException(422,str(exc)) from None
        except Exception:
            logging.getLogger(__name__).exception("Analysis failed")
            raise HTTPException(500,"Analysis could not be completed.") from None
        finally:
            lock.release()
    return app

app=create_app()
