from datetime import date
from pathlib import Path
from typing import Literal, Annotated
from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import FileResponse, JSONResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel, Field, ConfigDict, FiniteFloat, StringConstraints
from .analytics import calculate, ResearchError, VERSION

Symbol = Annotated[str, StringConstraints(pattern=r'^[A-Za-z0-9._^=/-]{1,24}$')]
Positive = Annotated[FiniteFloat, Field(gt=0)]
class StrictModel(BaseModel):
    model_config=ConfigDict(extra='forbid')
class PriceRow(StrictModel):
    date: date
    values: list[Positive] = Field(min_length=2,max_length=50)
class ResearchRequest(StrictModel):
    symbols: list[Symbol] = Field(min_length=2,max_length=50)
    prices: list[PriceRow] = Field(min_length=31,max_length=5000)
    weights: list[FiniteFloat] | None = Field(default=None,max_length=50)
    as_of: date
    start_date: date | None = None
    source: str = Field(min_length=1,max_length=200)
    currency: Annotated[str,StringConstraints(pattern=r'^[A-Z]{3}$')] = 'USD'
    price_basis: Literal['adjusted','unadjusted','unknown'] = 'unknown'
    periods_per_year: int = Field(default=252,ge=1,le=366)
    risk_free_rate: FiniteFloat = Field(default=0.03,ge=-1,le=1)
    max_weight: FiniteFloat = Field(default=1,gt=0,le=1)

app=FastAPI(title='QuantDesk Q01 Research Engine',version=VERSION)
static=Path(__file__).parent/'static'
app.mount('/static',StaticFiles(directory=static),name='static')

@app.middleware('http')
async def local_only(request: Request, call_next):
    # Intended for loopback development only; do not publish this port.
    host=request.headers.get('host','').lower()
    if host not in {'127.0.0.1:8071','localhost:8071','127.0.0.1','localhost','testserver'}:
        return JSONResponse({'detail':'Untrusted host.'},status_code=403)
    origin=request.headers.get('origin')
    if origin and origin not in {'http://127.0.0.1:8071','http://localhost:8071'}:
        return JSONResponse({'detail':'Cross-origin request denied.'},status_code=403)
    if request.method=='POST':
        try:
            if not 0<int(request.headers.get('content-length','0'))<=12_000_000:
                return JSONResponse({'detail':'Request size missing or exceeds limit.'},status_code=413)
        except ValueError:
            return JSONResponse({'detail':'Invalid content length.'},status_code=400)
    return await call_next(request)

@app.get('/')
def home():
    return FileResponse(static/'index.html')
@app.get('/api/quant/health')
def health():
    return {'status':'ok','version':VERSION,'mode':'local research only'}
@app.post('/api/quant/analytics')
def analyze(req: ResearchRequest):
    try:
        return calculate(req)
    except ResearchError as e:
        raise HTTPException(422,str(e)) from e
